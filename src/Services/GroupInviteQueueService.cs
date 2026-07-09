using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using VRCGroupTools.Data;
using VRCGroupTools.Models;

namespace VRCGroupTools.Services;

public interface IGroupInviteQueueService
{
    int QueuedCount { get; }
    bool IsRunning { get; }
    bool IsPaused { get; }
    bool IsAwaitingRateLimit { get; }
    string? CurrentDisplay { get; }

    Task<int> EnqueueAsync(string groupId, IEnumerable<(string userId, string displayName)> users, bool prioritize = false);
    Task StopAsync(bool clearQueue);
    Task Pause();
    void Resume();
    Task PersistQueueAsync();
    bool IsUserQueued(string groupId, string userId);
}

public partial class GroupInviteQueueService : ObservableObject, IGroupInviteQueueService
{
    private const string PersistKey = "group_invite_queue_v1";

    private readonly IVRChatApiService _api;
    private readonly IDatabaseService _db;
    private readonly ICacheService _cache;
    private readonly IInviteSessionTracker _inviteSessionTracker;

    private readonly LinkedList<InviteQueueItem> _queue = new();
    private readonly HashSet<string> _queuedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _workerGate = new(1, 1);
    private readonly SemaphoreSlim _persistGate = new(1, 1);

    private CancellationTokenSource? _cts;
    private int _workerRunning; // 0/1
    private readonly Task _loadTask;

    [ObservableProperty] private int _queuedCount;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] private bool _isAwaitingRateLimit;
    [ObservableProperty] private string? _currentDisplay;

    private volatile bool _abortRateLimitBackoff;
    private readonly AccountRateLimiter _rateLimiter;

    [ObservableProperty] private string? _rateLimitStatusText;

    public GroupInviteQueueService(IVRChatApiService api, IDatabaseService db, ICacheService cache, IInviteSessionTracker inviteSessionTracker, AccountRateLimiter rateLimiter)
    {
        _api = api;
        _db = db;
        _cache = cache;
        _inviteSessionTracker = inviteSessionTracker;
        _rateLimiter = rateLimiter;
        _loadTask = LoadPersistedAsync();
    }

    public async Task<int> EnqueueAsync(string groupId, IEnumerable<(string userId, string displayName)> users, bool prioritize = false)
    {
        if (string.IsNullOrWhiteSpace(groupId) || users == null)
            return 0;

        await _loadTask;

        var added = 0;
        lock (_queuedKeys)
        {
            // When prioritizing, we want the batch to appear at the front in its original order.
            // Collect new items first, then prepend them in reverse so first item ends up at head.
            var newItems = new List<InviteQueueItem>();
            foreach (var (userId, displayName) in users)
            {
                if (string.IsNullOrWhiteSpace(userId))
                    continue;

                var key = MakeKey(groupId, userId);
                if (_queuedKeys.Add(key))
                {
                    newItems.Add(new InviteQueueItem
                    {
                        GroupId = groupId,
                        UserId = userId,
                        DisplayName = displayName ?? string.Empty
                    });
                    added++;
                }
            }

            if (prioritize)
            {
                // Prepend in reverse order so the original ordering is preserved at front.
                for (int i = newItems.Count - 1; i >= 0; i--)
                    _queue.AddFirst(newItems[i]);
            }
            else
            {
                foreach (var item in newItems)
                    _queue.AddLast(item);
            }
        }

        if (added > 0)
        {
            QueuedCount = _queuedKeys.Count;
            await PersistAsync();
            _ = RunWorkerAsync();
        }

        return added;
    }

    public async Task Pause()
    {
        IsPaused = true;
        await PersistAsync();
    }

    public void Resume()
    {
        IsPaused = false;
        _abortRateLimitBackoff = true;
    }

    public bool IsUserQueued(string groupId, string userId)
    {
        if (string.IsNullOrWhiteSpace(groupId) || string.IsNullOrWhiteSpace(userId))
            return false;
            
        var key = MakeKey(groupId, userId);
        lock (_queuedKeys)
        {
            return _queuedKeys.Contains(key);
        }
    }

    public async Task StopAsync(bool clearQueue)
    {
        _cts?.Cancel();

        if (clearQueue)
        {
            lock (_queuedKeys)
            {
                _queue.Clear();
                _queuedKeys.Clear();
            }

            QueuedCount = 0;
            CurrentDisplay = null;
            await PersistAsync();
        }
    }

    private async Task RunWorkerAsync()
    {
        if (Interlocked.Exchange(ref _workerRunning, 1) == 1)
            return;

        await _workerGate.WaitAsync();
        try
        {
            IsRunning = true;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;

            int accountRotationIndex = 0;

            while (!token.IsCancellationRequested && TryPeekQueue())
            {
                await WaitWhilePausedAsync(token);

                await CheckAndHandleExpiriesAsync(token);
                UpdateRateLimitStatusText();

                // --- Dynamically Load Accounts for this Batch ---
                var burstClients = new List<(System.Net.Http.HttpClient Client, string AccountName, string AccountId)>();
                VrChatAccountRegistry? registry = null;
                try
                {
                    registry = await _cache.LoadAsync<VrChatAccountRegistry>(VrChatAccountRegistry.CacheKey);
                    if (registry != null)
                    {
                        foreach (var account in registry.Accounts)
                        {
                            // Skip accounts that have been individually paused
                            if (account.IsPausedForInviting)
                            {
                                var pausedName = account.DisplayName ?? account.LoginUsername ?? account.UserId;
                                LoggingService.Debug("INVITE-QUEUE", $"Skipping {pausedName} — account is paused by user");
                                continue;
                            }

                            var session = await _cache.LoadAsync<CachedSession>(VrChatAccountStorageKeys.SessionFor(account.UserId));
                            if (session == null || string.IsNullOrEmpty(session.AuthCookie))
                                continue;

                            // Quick probe: verify the cookie is still accepted by VRChat before using it
                            var cookieValid = await ProbeSessionCookieAsync(session.AuthCookie, session.TwoFactorAuth);
                            if (!cookieValid)
                            {
                                var accName = account.DisplayName ?? account.LoginUsername ?? account.UserId;
                                LoggingService.Warn("INVITE-QUEUE", $"Skipping {accName} — session cookie is expired or invalid (possible IP change)");
                                continue;
                            }

                            var handler = new System.Net.Http.HttpClientHandler { UseCookies = false };
                            var client = new System.Net.Http.HttpClient(handler) { BaseAddress = new Uri("https://api.vrchat.cloud/api/1/") };
                            client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
                            
                            var cookies = new List<string> { $"auth={session.AuthCookie}" };
                            if (!string.IsNullOrEmpty(session.TwoFactorAuth)) cookies.Add($"twoFactorAuth={session.TwoFactorAuth}");
                            
                            client.DefaultRequestHeaders.Add("Cookie", string.Join("; ", cookies));
                            
                            var accountName = account.DisplayName ?? account.LoginUsername ?? account.UserId;
                            if (_rateLimiter.IsBlocked(account.UserId))
                            {
                                client.Dispose();
                                LoggingService.Debug("INVITE-QUEUE", $"Skipping {accountName} — account is in rate-limit cooldown");
                                continue;
                            }
                            burstClients.Add((client, accountName, account.UserId));
                        }
                    }
                }
                catch (Exception ex)
                {
                    LoggingService.Warn("INVITE-QUEUE", $"Could not load multi-account clients — falling back to primary account. Reason: {ex.Message}");
                }

                var useBurst = burstClients.Count > 0;

                // Load group configs for per-group account filtering
                List<GroupConfiguration>? groupConfigs = null;
                try { groupConfigs = await _cache.LoadAsync<List<GroupConfiguration>>("MainVM_ManagedGroups"); } catch { }

                // If all sending routes are blocked by cooldown, wait briefly and retry
                var primaryAccountId = _api.CurrentUserId ?? "primary";
                if (!useBurst && _rateLimiter.IsBlocked(primaryAccountId))
                {
                    LoggingService.Debug("INVITE-QUEUE", "All accounts are in rate-limit cooldown — waiting 5 s before retrying");
                    try { await Task.Delay(5_000, token); } catch { }
                    continue;
                }

                // If no burst clients and primary account is individually paused, wait and retry
                if (!useBurst && registry?.Accounts.Any(a =>
                        string.Equals(a.UserId, primaryAccountId, StringComparison.OrdinalIgnoreCase)
                        && a.IsPausedForInviting) == true)
                {
                    LoggingService.Debug("INVITE-QUEUE", "Primary account is individually paused — waiting 5 s before retry");
                    try { await Task.Delay(5_000, token); } catch { }
                    continue;
                }

                int batchSize = useBurst ? burstClients.Count : 1;
                var batchTasks = new List<Task>();

                for (int i = 0; i < batchSize; i++)
                {
                    if (!TryDequeueFront(out var item, _api.CurrentGroupId))
                        break;

                    // Filter burst clients to those assigned to this item's group
                    var eligibleClients = useBurst
                        ? GetEligibleClientsForGroup(burstClients, item.GroupId, groupConfigs)
                        : [];
                    var useEligible = eligibleClients.Count > 0;

                    var clientIndex = useEligible ? ((accountRotationIndex + i) % eligibleClients.Count) : 0;
                    var accountId = useEligible ? eligibleClients[clientIndex].AccountId : primaryAccountId;

                    batchTasks.Add(Task.Run(async () => {
                        CurrentDisplay = FormatDisplayName(item.DisplayName, item.UserId);

                        string senderName = useEligible
                            ? eligibleClients[clientIndex].AccountName
                            : (_api.CurrentUserDisplayName ?? _api.CurrentUserId ?? "CurrentAccount");

                        try
                        {
                            // Check both GroupMembers table AND InviteAttempts (where Load Members to DB writes)
                            var alreadyInGroup = await _db.IsUserAlreadyInGroupCacheAsync(item.GroupId, item.UserId);
                            if (alreadyInGroup)
                            {
                                await _db.SaveInviteAttemptAsync(item.GroupId, item.UserId, item.DisplayName, false, "Skipped: user already in group (cached)");
                                LoggingService.Debug("INVITE-QUEUE", $"[{senderName}] Skipped {item.DisplayName} — already a group member (from local cache)");
                                return;
                            }

                            bool success = false;
                            string? errorMsg = null;
                            int hourCount = 0;

                            if (useEligible)
                            {
                                var client = eligibleClients[clientIndex].Client;
                                var payload = System.Text.Json.JsonSerializer.Serialize(new { userId = item.UserId }, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                                var content = new System.Net.Http.StringContent(payload, System.Text.Encoding.UTF8, "application/json");
                                
                                if (!token.IsCancellationRequested && !IsPaused)
                                {
                                    var response = await client.PostAsync($"groups/{item.GroupId}/invites?apiKey=JlE5Jldo5Jibnk5O5hTx6XVqsJu4WJ26", content, token);

                                    if (response.IsSuccessStatusCode)
                                    {
                                        success = true;
                                        _rateLimiter.RecordSuccess(accountId);
                                        hourCount = _rateLimiter.GetHourCount(accountId);
                                        if (hourCount >= AccountRateLimiter.WarnThreshold)
                                            LoggingService.Warn("INVITE-QUEUE", $"[{senderName}] Approaching rate limit — {hourCount} invites in the past hour.");
                                    }
                                    else if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                                    {
                                        var entered = _rateLimiter.RecordFailure(accountId, isHttp429: true, isErrorFailure: true);
                                        LogRateLimitEscalation(senderName, entered, accountId);
                                        errorMsg = "429";
                                    }
                                    else
                                    {
                                        var rawBody = await response.Content.ReadAsStringAsync();
                                        try
                                        {
                                            var errDoc = System.Text.Json.JsonDocument.Parse(rawBody);
                                            if (errDoc.RootElement.TryGetProperty("error", out var errObj))
                                            {
                                                var msg = errObj.TryGetProperty("message", out var m) ? m.GetString() : null;
                                                var code = errObj.TryGetProperty("status_code", out var sc) ? sc.GetInt32().ToString() : ((int)response.StatusCode).ToString();
                                                errorMsg = $"HTTP {code}: {msg ?? rawBody}";
                                            }
                                            else
                                            {
                                                errorMsg = $"HTTP {(int)response.StatusCode}: {rawBody}";
                                            }
                                        }
                                        catch
                                        {
                                            errorMsg = $"HTTP {(int)response.StatusCode}: {rawBody}";
                                        }
                                        _rateLimiter.RecordFailure(accountId, isHttp429: false, isErrorFailure: true);
                                    }
                                }
                            }
                            else
                            {
                                (success, errorMsg) = await _api.SendGroupInviteWithReasonAsync(item.GroupId, item.UserId, token, () => _abortRateLimitBackoff, () => IsPaused, w => IsAwaitingRateLimit = w);
                                if (success)
                                {
                                    _rateLimiter.RecordSuccess(accountId);
                                    hourCount = _rateLimiter.GetHourCount(accountId);
                                    if (hourCount >= AccountRateLimiter.WarnThreshold)
                                        LoggingService.Warn("INVITE-QUEUE", $"[{senderName}] Approaching rate limit — {hourCount} invites in the past hour.");
                                }
                                else
                                {
                                    bool is429 = errorMsg == "429";
                                    var entered = _rateLimiter.RecordFailure(accountId, isHttp429: is429, isErrorFailure: true);
                                    LogRateLimitEscalation(senderName, entered, accountId);
                                }
                            }

                            if (success)
                                LoggingService.Success("INVITE-QUEUE", $"[{senderName}] Invited {item.DisplayName} successfully — {hourCount} sent this hour");
                            else
                                LoggingService.Warn("INVITE-QUEUE", $"[{senderName}] Invite to {item.DisplayName} failed — {errorMsg ?? "unknown reason"}");

                            await _db.SaveInviteAttemptAsync(item.GroupId, item.UserId, item.DisplayName, success, success ? null : errorMsg);

                            if (success)
                            {
                                await _db.SaveGroupInviteSentAsync(item.GroupId, item.UserId, item.DisplayName, DateTime.UtcNow);
                                _inviteSessionTracker.Increment(item.GroupId);
                            }
                        }
                        catch (Exception ex)
                        {
                            LoggingService.Error("INVITE-QUEUE", ex, $"[{senderName}] Unexpected error while inviting {item.DisplayName}");
                        }
                        finally
                        {
                            lock (_queuedKeys)
                            {
                                _queuedKeys.Remove(MakeKey(item.GroupId, item.UserId));
                                QueuedCount = _queuedKeys.Count;
                            }
                        }
                    }));
                }

                if (burstClients.Count > 0)
                {
                    accountRotationIndex = (accountRotationIndex + batchTasks.Count) % burstClients.Count;
                }

                if (batchTasks.Count > 0)
                {
                    try { await Task.WhenAll(batchTasks); } catch { }
                    await PersistAsync();

                    for (int i = 0; i < 390; i++)
                    {
                        if (token.IsCancellationRequested || IsPaused) break;
                        await Task.Delay(100, token);
                    }
                }

                foreach (var clientObj in burstClients)
                {
                    clientObj.Client.Dispose();
                }
            }
        }
        finally
        {
            IsRunning = false;
            CurrentDisplay = null;
            _workerGate.Release();
            Interlocked.Exchange(ref _workerRunning, 0);
        }
    }

    // Returns the subset of burstClients assigned to the given group.
    // Falls back to all clients if the group has no specific assignment.
    private static List<(System.Net.Http.HttpClient Client, string AccountName, string AccountId)> GetEligibleClientsForGroup(
        List<(System.Net.Http.HttpClient Client, string AccountName, string AccountId)> allClients,
        string groupId,
        List<GroupConfiguration>? groupConfigs)
    {
        if (groupConfigs == null || groupConfigs.Count == 0)
            return allClients;

        var config = groupConfigs.FirstOrDefault(g =>
            string.Equals(g.GroupId, groupId, StringComparison.OrdinalIgnoreCase));

        if (config?.AssignedAccountIds == null || config.AssignedAccountIds.Count == 0)
            return allClients;

        var filtered = allClients
            .Where(c => config.AssignedAccountIds.Any(id =>
                string.Equals(id, c.AccountId, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        return filtered.Count > 0 ? filtered : allClients;
    }

    private async Task LoadPersistedAsync()
    {
        try
        {
            var list = await _cache.LoadAsync<List<InviteQueueItem>>(PersistKey) ?? [];
            if (list.Count == 0)
            {
                QueuedCount = 0;
                return;
            }

            lock (_queuedKeys)
            {
                foreach (var item in list.Where(i => !string.IsNullOrWhiteSpace(i.GroupId) && !string.IsNullOrWhiteSpace(i.UserId)))
                {
                    var key = MakeKey(item.GroupId, item.UserId);
                    if (_queuedKeys.Add(key))
                        _queue.AddLast(item);
                }

                QueuedCount = _queuedKeys.Count;
            }

            if (QueuedCount > 0)
                _ = RunWorkerAsync();
        }
        catch (Exception ex)
        {
            LoggingService.Warn("INVITE-QUEUE", $"Could not restore persisted invite queue from cache — starting with an empty queue. Reason: {ex.Message}");
        }
    }

    private async Task PersistAsync()
    {
        // Serialize a snapshot to cache; guard so overlapping persists don't thrash.
        await _persistGate.WaitAsync();
        try
        {
            InviteQueueItem[] snapshot;
            lock (_queuedKeys)
            {
                snapshot = [.. _queue];  // LinkedList<T> is IEnumerable, this works
            }

            await _cache.SaveAsync(PersistKey, snapshot.ToList());
        }
        catch (Exception ex)
        {
            LoggingService.Warn("INVITE-QUEUE", $"Failed to persist invite queue to cache — queue state may be lost on restart. Reason: {ex.Message}");
        }
        finally
        {
            _persistGate.Release();
        }
    }

    public Task PersistQueueAsync() => PersistAsync();

    private async Task WaitWhilePausedAsync(CancellationToken token)
    {
        while (IsPaused && !token.IsCancellationRequested)
            await Task.Delay(100, token);
    }

    private static string FormatDisplayName(string? displayName, string userId)
    {
        var name = (displayName ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(name))
            return userId;

        var uidSuffix = $" ({userId})";
        if (!string.IsNullOrWhiteSpace(userId) &&
            name.EndsWith(uidSuffix, StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^uidSuffix.Length].TrimEnd();
        }

        var usrIndex = name.IndexOf(" (usr_", StringComparison.OrdinalIgnoreCase);
        if (usrIndex > 0 && name.EndsWith(")", StringComparison.Ordinal))
            name = name[..usrIndex].TrimEnd();

        return string.IsNullOrWhiteSpace(name) ? userId : name;
    }

    private static string MakeKey(string groupId, string userId) => $"{groupId}:{userId}";

    /// <summary>Returns true if the queue has at least one item (lock-free peek).</summary>
    private bool TryPeekQueue()
    {
        lock (_queuedKeys)
            return _queue.Count > 0;
    }

    /// <summary>
    /// Removes and returns the next item to send. Prefers an item belonging to
    /// <paramref name="preferredGroupId"/> (the currently active group) so switching groups
    /// in the UI actually redirects sending instead of waiting behind another group's backlog.
    /// Falls back to plain FIFO order when the preferred group has nothing queued.
    /// </summary>
    private bool TryDequeueFront(out InviteQueueItem item, string? preferredGroupId = null)
    {
        lock (_queuedKeys)
        {
            if (_queue.First == null) { item = default!; return false; }

            if (!string.IsNullOrWhiteSpace(preferredGroupId))
            {
                for (var node = _queue.First; node != null; node = node.Next)
                {
                    if (string.Equals(node.Value.GroupId, preferredGroupId, StringComparison.OrdinalIgnoreCase))
                    {
                        item = node.Value;
                        _queue.Remove(node);
                        return true;
                    }
                }
            }

            item = _queue.First.Value;
            _queue.RemoveFirst();
            return true;
        }
    }

    // ── Rate-limit helpers ─────────────────────────────────────────────────────

    private async Task CheckAndHandleExpiriesAsync(CancellationToken token)
    {
        foreach (var id in _rateLimiter.GetAllIds())
        {
            var (justExpired, was) = _rateLimiter.CheckExpiry(id);
            if (!justExpired) continue;

            if (was == CooldownLevel.Hard)
            {
                bool stillLimited = await ProbeAccountForRateLimitAsync(id);
                if (stillLimited)
                {
                    _rateLimiter.SetExtended(id);
                    LoggingService.Error("INVITE-QUEUE", $"[{id}] Account still rate-limited after 1 hour. Entering 12-hour extended cooldown.");
                }
                else
                {
                    _rateLimiter.SetResumed(id);
                    LoggingService.Info("INVITE-QUEUE", $"[{id}] One-hour cooldown complete. Resuming normal operation.");
                }
            }
            else if (was == CooldownLevel.Extended)
            {
                _rateLimiter.SetExtendedResumed(id);
                LoggingService.Info("INVITE-QUEUE", $"[{id}] Extended 12-hour cooldown complete. Resuming normal operation.");
            }
        }
    }

    private void LogRateLimitEscalation(string accountLabel, CooldownLevel entered, string accountId)
    {
        switch (entered)
        {
            case CooldownLevel.Soft:
                LoggingService.Error("INVITE-QUEUE", $"[{accountLabel}] Rate limit detected. Pausing for 60 seconds.");
                break;
            case CooldownLevel.Hard:
                LoggingService.Error("INVITE-QUEUE", $"[{accountLabel}] Rate limit detected again after cooldown. Entering 1-hour safety pause.");
                break;
        }
        UpdateRateLimitStatusText();
    }

    private void UpdateRateLimitStatusText()
    {
        var (worst, resumedLabel) = _rateLimiter.GetWorstState();
        RateLimitStatusText = worst switch
        {
            CooldownLevel.Hard     => "Auto-Paused — Rate Limit Detected",
            CooldownLevel.Extended => "Auto-Paused — Extended Cooldown (12 Hours)",
            CooldownLevel.Resumed  => resumedLabel != null ? $"Resumed — {resumedLabel}" : null,
            _                      => null
        };
    }

    private async Task<bool> ProbeAccountForRateLimitAsync(string accountId)
    {
        try
        {
            var session = await _cache.LoadAsync<CachedSession>(VrChatAccountStorageKeys.SessionFor(accountId));
            if (session is null || string.IsNullOrEmpty(session.AuthCookie)) return false;

            using var handler = new System.Net.Http.HttpClientHandler { UseCookies = false };
            using var client  = new System.Net.Http.HttpClient(handler);
            client.DefaultRequestHeaders.Add("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
            client.DefaultRequestHeaders.Add("Cookie",
                string.IsNullOrEmpty(session.TwoFactorAuth)
                    ? $"auth={session.AuthCookie}"
                    : $"auth={session.AuthCookie}; twoFactorAuth={session.TwoFactorAuth}");
            return await AccountRateLimiter.IsStillRateLimitedAsync(client);
        }
        catch { return false; }
    }

    /// <summary>
    /// Sends a lightweight GET auth/user with the given cookies using a throw-away HttpClient.
    /// Returns true if VRChat accepts the session (no requiresTwoFactorAuth in response).
    /// </summary>
    private static async Task<bool> ProbeSessionCookieAsync(string authCookie, string? twoFactorCookie)
    {
        try
        {
            const string probeUrl = "https://api.vrchat.cloud/api/1/auth/user?apiKey=JlE5Jldo5Jibnk5O5hTx6XVqsJu4WJ26";
            using var handler = new System.Net.Http.HttpClientHandler { UseCookies = false };
            using var client  = new System.Net.Http.HttpClient(handler);
            client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");

            var cookies = $"auth={authCookie}";
            if (!string.IsNullOrEmpty(twoFactorCookie))
                cookies += $"; twoFactorAuth={twoFactorCookie}";
            client.DefaultRequestHeaders.Add("Cookie", cookies);

            var response = await client.GetAsync(probeUrl);
            if (!response.IsSuccessStatusCode) return false;

            var body = await response.Content.ReadAsStringAsync();
            var doc  = System.Text.Json.JsonDocument.Parse(body);
            return !doc.RootElement.TryGetProperty("requiresTwoFactorAuth", out _);
        }
        catch
        {
            return false;
        }
    }

    public class InviteQueueItem
    {
        public string GroupId { get; set; } = string.Empty;
        public string UserId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
    }
}

