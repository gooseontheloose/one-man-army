using System.Net;
using System.Net.Http;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace VRCGroupTools.Services;

public class AccountActionResult
{
    public string AccountName { get; set; } = string.Empty;
    public bool Success { get; set; }
    public string StatusMessage { get; set; } = string.Empty;
    public int Count { get; set; }
}

public class ModerationReportRequest
{
    public string ContentId { get; set; } = string.Empty;
    public string Type { get; set; } = "user";
    public string Category { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

/// <summary>
/// Builds a per-account HttpClient pool (same pattern as MultiAccountScannerService)
/// and dispatches write actions — join group, accept join requests, submit reports —
/// across all slots in parallel.
/// </summary>
public sealed class MultiAccountActionService : IDisposable
{
    private const string BaseUrl = "https://api.vrchat.cloud/api/1/";
    private const string ApiKey = "JlE5Jldo5Jibnk5O5hTx6XVqsJu4WJ26";

    private readonly List<ActionSlot> _slots = [];

    private MultiAccountActionService() { }

    public static async Task<MultiAccountActionService> CreateAsync(
        ICacheService cacheService,
        string primaryAuthCookie,
        string? primaryTwoFactorCookie,
        string primaryDisplayName = "primary")
    {
        var svc = new MultiAccountActionService();
        svc.AddSlot(primaryAuthCookie, primaryTwoFactorCookie, primaryDisplayName);

        try
        {
            var registry = await cacheService.LoadAsync<VrChatAccountRegistry>(VrChatAccountRegistry.CacheKey);
            if (registry?.Accounts != null)
            {
                foreach (var account in registry.Accounts)
                {
                    if (string.IsNullOrWhiteSpace(account.UserId)) continue;

                    var session = await cacheService.LoadAsync<CachedSession>(
                        VrChatAccountStorageKeys.SessionFor(account.UserId));

                    if (session == null
                        || string.IsNullOrEmpty(session.AuthCookie)
                        || session.AuthCookie == primaryAuthCookie)
                        continue;

                    svc.AddSlot(session.AuthCookie, session.TwoFactorAuth,
                        account.DisplayName ?? account.UserId);
                }
            }
        }
        catch (Exception ex)
        {
            LoggingService.Warn("MULTI-ACTION", $"Could not load extra account sessions — will proceed with primary account only. Reason: {ex.Message}");
        }

        LoggingService.Info("MULTI-ACTION", $"Account pool ready with {svc._slots.Count} slot(s) — actions will run across all accounts in parallel");

        var rankTasks = svc._slots.Select(async slot =>
        {
            slot.IsVisitor = await CheckIsVisitorAsync(slot);
            if (slot.IsVisitor)
                LoggingService.Warn("MULTI-ACTION", $"[{slot.Label}] Visitor rank — will be skipped for report submissions");
        }).ToList();
        await Task.WhenAll(rankTasks);

        return svc;
    }

    private void AddSlot(string authCookie, string? twoFactorCookie, string label)
    {
        var cookieContainer = new CookieContainer();
        var baseUri = new Uri(BaseUrl);
        cookieContainer.Add(baseUri, new Cookie("auth", authCookie, "/", ".vrchat.cloud"));
        if (!string.IsNullOrEmpty(twoFactorCookie))
            cookieContainer.Add(baseUri, new Cookie("twoFactorAuth", twoFactorCookie, "/", ".vrchat.cloud"));

        var handler = new HttpClientHandler
        {
            CookieContainer = cookieContainer,
            UseCookies = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        var client = new HttpClient(handler) { BaseAddress = new Uri(BaseUrl) };
        client.DefaultRequestHeaders.Add("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.Add("Accept", "application/json");

        _slots.Add(new ActionSlot(client, label));
        LoggingService.Debug("MULTI-ACTION", $"Registered account slot: {label}");
    }

    public int SlotCount => _slots.Count;

    // ── Join Group ──────────────────────────────────────────────────────────

    /// <summary>
    /// Every account slot calls POST /groups/{groupId}/join simultaneously.
    /// </summary>
    public async Task<List<AccountActionResult>> JoinGroupAllAsync(
        string groupId, IProgress<string>? progress = null)
    {
        var tasks = _slots.Select(slot => Task.Run(async () =>
        {
            await slot.Semaphore.WaitAsync();
            try
            {
                progress?.Report($"[{slot.Label}] Joining {groupId}…");
                var body = new StringContent("{}", Encoding.UTF8, "application/json");
                var resp = await slot.Client.PostAsync($"groups/{groupId}/join?apiKey={ApiKey}", body);
                var raw = await resp.Content.ReadAsStringAsync();

                if (resp.IsSuccessStatusCode)
                    return new AccountActionResult { AccountName = slot.Label, Success = true, StatusMessage = "Joined ✓" };

                var msg = ExtractErrorMessage(raw);
                // 400 with "already" means already a member — treat as soft success
                if (resp.StatusCode == System.Net.HttpStatusCode.BadRequest
                    && msg.Contains("already", StringComparison.OrdinalIgnoreCase))
                    return new AccountActionResult { AccountName = slot.Label, Success = true, StatusMessage = "Already a member" };

                return new AccountActionResult
                {
                    AccountName = slot.Label,
                    Success = false,
                    StatusMessage = $"Failed ({(int)resp.StatusCode}): {msg}"
                };
            }
            catch (Exception ex)
            {
                return new AccountActionResult { AccountName = slot.Label, Success = false, StatusMessage = $"Error: {ex.Message}" };
            }
            finally
            {
                slot.Semaphore.Release();
            }
        })).ToList();

        return [.. await Task.WhenAll(tasks)];
    }

    // ── Accept Join Requests ────────────────────────────────────────────────

    /// <summary>
    /// For each slot: GET pending join requests for the group, then PUT accept on each one.
    /// Slots that are not managers of the group receive a 403 and report that gracefully.
    /// </summary>
    public async Task<List<AccountActionResult>> AcceptAllJoinRequestsAsync(
        string groupId, IProgress<string>? progress = null)
    {
        var tasks = _slots.Select(slot => Task.Run(async () =>
        {
            await slot.Semaphore.WaitAsync();
            try
            {
                progress?.Report($"[{slot.Label}] Fetching join requests…");
                var getResp = await slot.Client.GetAsync($"groups/{groupId}/requests?apiKey={ApiKey}&n=100");
                if (!getResp.IsSuccessStatusCode)
                {
                    var code = (int)getResp.StatusCode;
                    return new AccountActionResult
                    {
                        AccountName = slot.Label,
                        Success = false,
                        StatusMessage = code == 403 ? "Not a manager of this group" : $"Could not fetch requests ({code})"
                    };
                }

                var json = await getResp.Content.ReadAsStringAsync();
                var arr = JsonConvert.DeserializeObject<JArray>(json);
                if (arr == null || arr.Count == 0)
                    return new AccountActionResult { AccountName = slot.Label, Success = true, StatusMessage = "No pending requests", Count = 0 };

                int accepted = 0, failed = 0;
                foreach (var item in arr)
                {
                    var requestId = item["id"]?.ToString();
                    if (string.IsNullOrEmpty(requestId)) continue;

                    var body = new StringContent(JsonConvert.SerializeObject(new { action = "accept" }),
                        Encoding.UTF8, "application/json");
                    var putResp = await slot.Client.PutAsync(
                        $"groups/{groupId}/requests/{requestId}?apiKey={ApiKey}", body);

                    if (putResp.IsSuccessStatusCode) accepted++;
                    else failed++;

                    await Task.Delay(150); // stay within per-account rate limit
                }

                return new AccountActionResult
                {
                    AccountName = slot.Label,
                    Success = true,
                    Count = accepted,
                    StatusMessage = failed > 0
                        ? $"Accepted {accepted}, failed {failed}"
                        : $"Accepted {accepted} request(s) ✓"
                };
            }
            catch (Exception ex)
            {
                return new AccountActionResult { AccountName = slot.Label, Success = false, StatusMessage = $"Error: {ex.Message}" };
            }
            finally
            {
                slot.Semaphore.Release();
            }
        })).ToList();

        return [.. await Task.WhenAll(tasks)];
    }

    // ── Moderation Reports ──────────────────────────────────────────────────

    /// <summary>
    /// Every account slot submits POST /moderationReports with a random 2-10 second
    /// stagger between each submission to avoid simultaneous hits.
    /// </summary>
    public async Task<List<AccountActionResult>> SubmitReportAllAsync(
        ModerationReportRequest request, IProgress<string>? progress = null)
    {
        var payload = JsonConvert.SerializeObject(new
        {
            contentId = request.ContentId,
            type = request.Type,
            category = request.Category,
            reason = request.Reason,
            description = request.Description
        });

        var rng = new Random();
        var results = new List<AccountActionResult>();

        for (int i = 0; i < _slots.Count; i++)
        {
            var slot = _slots[i];

            if (i > 0)
            {
                var delayMs = rng.Next(2000, 10001);
                progress?.Report($"[{i}/{_slots.Count}] Waiting {delayMs / 1000.0:F1}s before next account…");
                await Task.Delay(delayMs);
            }

            if (slot.IsVisitor)
            {
                results.Add(new AccountActionResult
                {
                    AccountName = slot.Label,
                    Success = false,
                    StatusMessage = "Skipped — Visitor rank cannot submit reports"
                });
                continue;
            }

            await slot.Semaphore.WaitAsync();
            try
            {
                progress?.Report($"[{i + 1}/{_slots.Count}] Submitting report from {slot.Label}…");
                var body = new StringContent(payload, Encoding.UTF8, "application/json");
                var resp = await slot.Client.PostAsync($"moderationReports?apiKey={ApiKey}", body);
                var raw = await resp.Content.ReadAsStringAsync();

                if (resp.IsSuccessStatusCode)
                {
                    LoggingService.Info("MULTI-ACTION", $"[{slot.Label}] Report submitted ✓");
                    results.Add(new AccountActionResult { AccountName = slot.Label, Success = true, StatusMessage = "Report submitted ✓" });
                }
                else
                {
                    var msg = ExtractErrorMessage(raw);
                    LoggingService.Warn("MULTI-ACTION", $"[{slot.Label}] Report failed ({(int)resp.StatusCode}): {msg}");
                    results.Add(new AccountActionResult
                    {
                        AccountName = slot.Label,
                        Success = false,
                        StatusMessage = $"Failed ({(int)resp.StatusCode}): {msg}"
                    });
                }
            }
            catch (Exception ex)
            {
                results.Add(new AccountActionResult { AccountName = slot.Label, Success = false, StatusMessage = $"Error: {ex.Message}" });
            }
            finally
            {
                slot.Semaphore.Release();
            }
        }

        return results;
    }

    // ── Friend Requests ─────────────────────────────────────────────────────

    // Refills 1 token every `refillSeconds`; optional random jitter added on top.
    private sealed class TokenBucket(double refillSeconds, double maxJitterSeconds = 0)
    {
        private double _tokens = 1.0;
        private DateTime _lastRefill = DateTime.UtcNow;
        private readonly Random _rng = new();

        public async Task ConsumeAsync()
        {
            var now = DateTime.UtcNow;
            _tokens = Math.Min(1.0, _tokens + (now - _lastRefill).TotalSeconds / refillSeconds);
            _lastRefill = now;

            if (_tokens < 1.0)
            {
                var waitMs = (int)((1.0 - _tokens) * refillSeconds * 1000);
                await Task.Delay(waitMs);
                _tokens = 0.0;
            }
            else
            {
                _tokens -= 1.0;
            }

            if (maxJitterSeconds > 0)
                await Task.Delay(TimeSpan.FromSeconds(_rng.NextDouble() * maxJitterSeconds));
        }
    }

    public async Task<List<AccountActionResult>> SendFriendRequestAllAsync(
        string targetUserId, IProgress<string>? progress = null, Action<AccountActionResult>? onResult = null)
    {
        var results = new List<AccountActionResult>();
        var bucket = new TokenBucket(refillSeconds: 10.0, maxJitterSeconds: 5.0); // 10–15s between requests
        string? rateLimitMessage = null;

        foreach (var slot in _slots)
        {
            // If we hit a 429 earlier, skip remaining accounts immediately
            if (rateLimitMessage != null)
            {
                var skipped = new AccountActionResult
                {
                    AccountName = slot.Label,
                    Success = false,
                    StatusMessage = "Skipped — rate limited"
                };
                results.Add(skipped);
                onResult?.Invoke(skipped);
                continue;
            }

            await bucket.ConsumeAsync();
            progress?.Report($"[{slot.Label}] Sending friend request…");
            AccountActionResult result;
            try
            {
                var body = new StringContent("{}", Encoding.UTF8, "application/json");
                var resp = await slot.Client.PostAsync($"user/{targetUserId}/friendRequest?apiKey={ApiKey}", body);
                var raw = await resp.Content.ReadAsStringAsync();

                if (resp.IsSuccessStatusCode)
                {
                    LoggingService.Info("MULTI-ACTION", $"[{slot.Label}] Friend request sent to {targetUserId}");
                    result = new AccountActionResult { AccountName = slot.Label, Success = true, StatusMessage = "Friend request sent" };
                }
                else if (resp.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                {
                    // Extract Retry-After if VRChat sends it
                    var retryAfter = resp.Headers.RetryAfter?.Delta?.TotalSeconds
                        ?? (resp.Headers.RetryAfter?.Date != null
                            ? (resp.Headers.RetryAfter.Date!.Value - DateTimeOffset.UtcNow).TotalSeconds
                            : (double?)null);

                    rateLimitMessage = retryAfter is > 0
                        ? $"Rate limited — retry in {(int)retryAfter}s"
                        : "Rate limited — wait before retrying";

                    LoggingService.Warn("MULTI-ACTION", $"[{slot.Label}] {rateLimitMessage} — stopping remaining requests");
                    result = new AccountActionResult { AccountName = slot.Label, Success = false, StatusMessage = rateLimitMessage };
                }
                else
                {
                    var msg = ExtractErrorMessage(raw);
                    if (resp.StatusCode == System.Net.HttpStatusCode.BadRequest &&
                        (msg.Contains("already", StringComparison.OrdinalIgnoreCase) || msg.Contains("pending", StringComparison.OrdinalIgnoreCase)))
                    {
                        result = new AccountActionResult { AccountName = slot.Label, Success = true, StatusMessage = "Already friends or request pending" };
                    }
                    else
                    {
                        LoggingService.Warn("MULTI-ACTION", $"[{slot.Label}] Friend request failed ({(int)resp.StatusCode}): {msg}");
                        result = new AccountActionResult { AccountName = slot.Label, Success = false, StatusMessage = $"Failed ({(int)resp.StatusCode}): {msg}" };
                    }
                }
            }
            catch (Exception ex)
            {
                result = new AccountActionResult { AccountName = slot.Label, Success = false, StatusMessage = $"Error: {ex.Message}" };
            }

            results.Add(result);
            onResult?.Invoke(result);
        }
        return results;
    }

    // ── Avatar Change ────────────────────────────────────────────────────────

    public async Task<List<AccountActionResult>> ChangeAvatarAllAsync(
        string avatarId, IProgress<string>? progress = null)
    {
        var payload = JsonConvert.SerializeObject(new { currentAvatar = avatarId });
        var tasks = _slots.Select(slot => Task.Run(async () =>
        {
            await slot.Semaphore.WaitAsync();
            try
            {
                progress?.Report($"[{slot.Label}] Switching avatar…");
                var meResp = await slot.Client.GetAsync($"auth/user?apiKey={ApiKey}");
                if (!meResp.IsSuccessStatusCode)
                    return new AccountActionResult { AccountName = slot.Label, Success = false, StatusMessage = "Could not fetch account ID" };
                var meJson = await meResp.Content.ReadAsStringAsync();
                var meObj = JObject.Parse(meJson);
                var userId = meObj["id"]?.ToString();
                if (string.IsNullOrEmpty(userId))
                    return new AccountActionResult { AccountName = slot.Label, Success = false, StatusMessage = "Could not resolve user ID" };

                var body = new StringContent(payload, Encoding.UTF8, "application/json");
                var resp = await slot.Client.PutAsync($"users/{userId}?apiKey={ApiKey}", body);
                var raw = await resp.Content.ReadAsStringAsync();

                if (resp.IsSuccessStatusCode)
                {
                    LoggingService.Info("MULTI-ACTION", $"[{slot.Label}] Avatar changed to {avatarId}");
                    return new AccountActionResult { AccountName = slot.Label, Success = true, StatusMessage = "Avatar switched" };
                }

                var msg = ExtractErrorMessage(raw);
                LoggingService.Warn("MULTI-ACTION", $"[{slot.Label}] Avatar change failed ({(int)resp.StatusCode}): {msg}");
                return new AccountActionResult { AccountName = slot.Label, Success = false, StatusMessage = $"Failed ({(int)resp.StatusCode}): {msg}" };
            }
            catch (Exception ex)
            {
                return new AccountActionResult { AccountName = slot.Label, Success = false, StatusMessage = $"Error: {ex.Message}" };
            }
            finally { slot.Semaphore.Release(); }
        })).ToList();
        return [.. await Task.WhenAll(tasks)];
    }

    // ── helpers ─────────────────────────────────────────────────────────────

    private static string ExtractErrorMessage(string raw)
    {
        try
        {
            var obj = JsonConvert.DeserializeObject<JObject>(raw);
            return obj?["error"]?["message"]?.ToString()
                ?? obj?["message"]?.ToString()
                ?? Truncate(raw, 120);
        }
        catch { return Truncate(raw, 120); }
    }

    private static string Truncate(string s, int max) => s.Length > max ? s[..max] : s;

    public void Dispose()
    {
        foreach (var slot in _slots)
            slot.Dispose();
        _slots.Clear();
    }

    private static async Task<bool> CheckIsVisitorAsync(ActionSlot slot)
    {
        try
        {
            var resp = await slot.Client.GetAsync($"auth/user?apiKey={ApiKey}");
            if (!resp.IsSuccessStatusCode) return false;
            var json = await resp.Content.ReadAsStringAsync();
            var obj = JObject.Parse(json);
            var tags = obj["tags"]?.ToObject<List<string>>() ?? [];
            return !tags.Any(t => t.StartsWith("system_trust_"));
        }
        catch
        {
            return false;
        }
    }

    private sealed class ActionSlot(HttpClient client, string label) : IDisposable
    {
        public HttpClient Client { get; } = client;
        public string Label { get; } = label;
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public bool IsVisitor { get; set; }

        public void Dispose()
        {
            Semaphore.Dispose();
            Client.Dispose();
        }
    }
}
