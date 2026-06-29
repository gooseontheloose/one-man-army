using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Newtonsoft.Json.Linq;
using VRCGroupTools.Data;
using VRCGroupTools.Services;

namespace VRCGroupTools.ViewModels;

public partial class CombineSourceFile : ObservableObject
{
    [ObservableProperty] private string _filePath = string.Empty;
    [ObservableProperty] private int _userCount;
    [ObservableProperty] private string _parseStatus = "Not parsed";

    public string FileName => Path.GetFileName(FilePath);
}

public partial class ListCombinerViewModel : ObservableObject
{
    private readonly IGroupInviteQueueService _queue;
    private readonly IVRChatApiService _apiService;
    private readonly IDatabaseService _dbService;
    private readonly ICacheService _cacheService;
    private readonly IExportService _exportService;

    [ObservableProperty] private ObservableCollection<CombineSourceFile> _sourceFiles = new();
    [ObservableProperty] private ObservableCollection<FileUserRecord> _combinedUsers = new();
    [ObservableProperty] private int _totalUnique;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = "Add JSON files, then click Combine.";
    [ObservableProperty] private bool _export18PlusToFile;
    [ObservableProperty] private int _amountToQueue;

    public ListCombinerViewModel(
        IGroupInviteQueueService queue,
        IVRChatApiService apiService,
        IDatabaseService dbService,
        ICacheService cacheService,
        IExportService exportService)
    {
        _queue = queue;
        _apiService = apiService;
        _dbService = dbService;
        _cacheService = cacheService;
        _exportService = exportService;
    }

    [RelayCommand]
    private void AddFiles()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*",
            Title = "Select JSON list files to combine"
        };

        if (dialog.ShowDialog() != true) return;

        int added = 0;
        foreach (var path in dialog.FileNames)
        {
            if (SourceFiles.Any(f => f.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase)))
                continue;

            SourceFiles.Add(new CombineSourceFile { FilePath = path, ParseStatus = "Not parsed" });
            added++;
        }

        StatusMessage = added > 0
            ? $"{SourceFiles.Count} file(s) loaded. Click Combine to merge."
            : "All selected files were already in the list.";
        LoggingService.Debug("LIST-COMBINER", $"Added {added} file(s), total: {SourceFiles.Count}");
    }

    [RelayCommand]
    private void RemoveFile(CombineSourceFile? file)
    {
        if (file == null) return;
        SourceFiles.Remove(file);
        StatusMessage = $"{SourceFiles.Count} file(s) in list.";
    }

    [RelayCommand]
    private void ClearAll()
    {
        SourceFiles.Clear();
        CombinedUsers.Clear();
        TotalUnique = 0;
        StatusMessage = "Add JSON files, then click Combine.";
        LoggingService.Debug("LIST-COMBINER", "Cleared all files and combined list");
    }

    [RelayCommand]
    private async Task CombineAsync()
    {
        if (SourceFiles.Count == 0)
        {
            StatusMessage = "No files added — use 'Add Files' first.";
            return;
        }

        IsBusy = true;
        CombinedUsers.Clear();
        TotalUnique = 0;

        LoggingService.Info("LIST-COMBINER", $"Starting combine — {SourceFiles.Count} file(s)");

        try
        {
            var merged = new Dictionary<string, FileUserRecord>(StringComparer.OrdinalIgnoreCase);

            foreach (var src in SourceFiles)
            {
                src.ParseStatus = "Parsing...";
                StatusMessage = $"Parsing {src.FileName}...";

                try
                {
                    var parsed = await Task.Run(() => ParseJsonFile(src.FilePath));
                    int dupes = 0;

                    foreach (var u in parsed)
                    {
                        if (!merged.TryGetValue(u.UserId, out var existing))
                        {
                            merged[u.UserId] = u;
                        }
                        else
                        {
                            dupes++;
                            if (string.IsNullOrEmpty(existing.DisplayName) && !string.IsNullOrEmpty(u.DisplayName))
                                existing.DisplayName = u.DisplayName;
                        }
                    }

                    src.UserCount = parsed.Count;
                    src.ParseStatus = $"{parsed.Count} users ({dupes} dupes skipped)";
                    LoggingService.Debug("LIST-COMBINER", $"{src.FileName}: {parsed.Count} parsed, {dupes} duplicate(s)");
                }
                catch (Exception ex)
                {
                    src.ParseStatus = $"Error: {ex.Message}";
                    LoggingService.Warn("LIST-COMBINER", $"Failed to parse {src.FileName}: {ex.Message}");
                }
            }

            var sorted = merged.Values.OrderBy(u => u.DisplayName).ToList();

            Application.Current.Dispatcher.Invoke(() =>
            {
                CombinedUsers = new ObservableCollection<FileUserRecord>(sorted);
                TotalUnique = CombinedUsers.Count;
                StatusMessage = $"Combined: {TotalUnique} unique users from {SourceFiles.Count} file(s).";
            });

            LoggingService.Success("LIST-COMBINER", $"Merge complete — {TotalUnique} unique users");
        }
        catch (Exception ex)
        {
            StatusMessage = $"Combine error: {ex.Message}";
            LoggingService.Error("LIST-COMBINER", ex, "Combine failed");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SaveToFileAsync()
    {
        if (CombinedUsers.Count == 0)
        {
            StatusMessage = "Nothing to save — run Combine first.";
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "JSON files (*.json)|*.json",
            FileName = $"combined_users_{DateTime.Now:yyyy-MM-dd_HH-mm}.json",
            Title = "Save Combined User List"
        };

        if (dialog.ShowDialog() != true) return;

        IsBusy = true;
        try
        {
            var output = CombinedUsers
                .Select(u => new { UserId = u.UserId, DisplayName = u.DisplayName })
                .OrderBy(u => u.DisplayName)
                .ToList();

            var json = Newtonsoft.Json.JsonConvert.SerializeObject(output, Newtonsoft.Json.Formatting.Indented);
            await File.WriteAllTextAsync(dialog.FileName, json, System.Text.Encoding.UTF8);

            StatusMessage = $"Saved {CombinedUsers.Count} users → {Path.GetFileName(dialog.FileName)}";
            LoggingService.Success("LIST-COMBINER", $"Exported {CombinedUsers.Count} users to {dialog.FileName}");
        }
        catch (Exception ex)
        {
            StatusMessage = $"Save failed: {ex.Message}";
            LoggingService.Error("LIST-COMBINER", ex, "Save to file failed");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task LoadIntoQueueAsync() => await QueueInternalAsync(ageCheck: false);

    [RelayCommand]
    private async Task LoadIntoQueueWith18PlusAsync() => await QueueInternalAsync(ageCheck: true);

    private async Task QueueInternalAsync(bool ageCheck)
    {
        if (IsBusy) return;
        if (CombinedUsers.Count == 0)
        {
            StatusMessage = "No combined users — run Combine first.";
            return;
        }

        var groupId = _apiService.CurrentGroupId;
        if (string.IsNullOrEmpty(groupId))
        {
            MessageBox.Show("No group configured. Please select a group first.", "No Group", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        IsBusy = true;
        StatusMessage = ageCheck ? "Starting 18+ check (multi-account)..." : "Loading into queue...";

        try
        {
            var candidates = CombinedUsers.Where(u => u.Status == "Loaded").ToList();
            if (AmountToQueue > 0) candidates = candidates.Take(AmountToQueue).ToList();

            if (candidates.Count == 0)
            {
                StatusMessage = "No unprocessed users left — all are queued or skipped.";
                return;
            }

            LoggingService.Info("LIST-COMBINER", $"Queue operation — {candidates.Count} candidates, ageCheck={ageCheck}");

            await Task.Run(async () =>
            {
                var attemptedIds = await _dbService.GetInviteAttemptedUserIdsAsync(groupId);
                var eligible = new List<FileUserRecord>();
                int skippedQ = 0, skippedI = 0, skippedG = 0;

                // Local pre-filter
                Application.Current.Dispatcher.Invoke(() => StatusMessage = "Running local checks...");
                foreach (var u in candidates)
                {
                    if (_queue.IsUserQueued(groupId, u.UserId))
                    {
                        skippedQ++;
                        _ = Application.Current.Dispatcher.InvokeAsync(() => u.Status = "Skipped (In Queue)");
                        continue;
                    }
                    if (attemptedIds.Contains(u.UserId))
                    {
                        skippedI++;
                        _ = Application.Current.Dispatcher.InvokeAsync(() => u.Status = "Skipped (Invited)");
                        continue;
                    }
                    if (await _dbService.IsUserAlreadyInGroupCacheAsync(groupId, u.UserId))
                    {
                        skippedG++;
                        _ = Application.Current.Dispatcher.InvokeAsync(() => u.Status = "Skipped (In Group)");
                        continue;
                    }
                    eligible.Add(u);
                }

                LoggingService.Debug("LIST-COMBINER", $"Local filter — {eligible.Count} eligible, {skippedQ+skippedI+skippedG} skipped");

                if (eligible.Count == 0)
                {
                    Application.Current.Dispatcher.Invoke(() => StatusMessage = "All candidates already processed.");
                    return;
                }

                List<(string UserId, string DisplayName)> toEnqueue;
                int not18Plus = 0;

                if (ageCheck)
                {
                    Application.Current.Dispatcher.Invoke(() =>
                        StatusMessage = $"Checking 18+ for {eligible.Count} users with all saved accounts...");

                    var ageResults = await RunParallelAgeCheckAsync(eligible);
                    toEnqueue = new List<(string, string)>();

                    foreach (var u in eligible)
                    {
                        if (ageResults.TryGetValue(u.UserId, out bool is18) && is18)
                        {
                            toEnqueue.Add((u.UserId, u.DisplayName));
                        }
                        else
                        {
                            not18Plus++;
                            _ = Application.Current.Dispatcher.InvokeAsync(() => u.Status = "Skipped (Not 18+)");
                            await _dbService.SaveInviteAttemptAsync(groupId, u.UserId, u.DisplayName, false, "Not 18+");
                        }
                    }

                    if (Export18PlusToFile && toEnqueue.Count > 0)
                        await _exportService.AppendVerifiedUsersAsync(toEnqueue);
                }
                else
                {
                    toEnqueue = eligible.Select(u => (u.UserId, u.DisplayName)).ToList();
                }

                if (toEnqueue.Count == 0)
                {
                    Application.Current.Dispatcher.Invoke(() =>
                        StatusMessage = $"0 eligible after 18+ filter — {not18Plus} not verified.");
                    return;
                }

                Application.Current.Dispatcher.Invoke(() =>
                    StatusMessage = $"Enqueuing {toEnqueue.Count} users...");

                var queued = await _queue.EnqueueAsync(groupId, toEnqueue);
                var queuedIds = new HashSet<string>(toEnqueue.Select(q => q.UserId), StringComparer.OrdinalIgnoreCase);

                Application.Current.Dispatcher.Invoke(() =>
                {
                    foreach (var u in eligible.Where(u => queuedIds.Contains(u.UserId)))
                        u.Status = "Queued";

                    TotalUnique = CombinedUsers.Count(u => u.Status == "Loaded");

                    var msg = $"Done — {queued} queued";
                    if (skippedQ + skippedI + skippedG > 0)
                        msg += $", {skippedQ + skippedI + skippedG} already processed";
                    if (not18Plus > 0)
                        msg += $", {not18Plus} not 18+";
                    StatusMessage = msg + ".";
                });

                LoggingService.Success("LIST-COMBINER", $"Queued {queued} users for group {groupId}");
            });
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
            LoggingService.Error("LIST-COMBINER", ex, "Queue operation failed");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<Dictionary<string, bool>> RunParallelAgeCheckAsync(List<FileUserRecord> users)
    {
        const string ApiKey = "JlE5Jldo5Jibnk5O5hTx6XVqsJu4WJ26";
        const string BaseUrl = "https://api.vrchat.cloud/api/1/";

        // Build a pool of HttpClients — one per saved account session
        var slots = new List<(HttpClient Client, string Label)>();

        var primarySession = await _cacheService.LoadAsync<CachedSession>("session");
        if (primarySession?.AuthCookie is { Length: > 0 } primaryCookie)
            slots.Add(BuildClient(primaryCookie, primarySession.TwoFactorAuth, "Primary", BaseUrl));

        try
        {
            var registry = await _cacheService.LoadAsync<VrChatAccountRegistry>(VrChatAccountRegistry.CacheKey);
            if (registry?.Accounts != null)
            {
                foreach (var acct in registry.Accounts)
                {
                    if (string.IsNullOrEmpty(acct.UserId)) continue;
                    var sess = await _cacheService.LoadAsync<CachedSession>(
                        VrChatAccountStorageKeys.SessionFor(acct.UserId));
                    if (sess?.AuthCookie is not { Length: > 0 } cookie) continue;
                    if (primarySession != null && cookie == primarySession.AuthCookie) continue;
                    slots.Add(BuildClient(cookie, sess.TwoFactorAuth, acct.DisplayName ?? acct.UserId, BaseUrl));
                }
            }
        }
        catch (Exception ex)
        {
            LoggingService.Warn("LIST-COMBINER", $"Could not load extra sessions for age check: {ex.Message}");
        }

        if (slots.Count == 0)
        {
            LoggingService.Warn("LIST-COMBINER", "No sessions available for age check — all users excluded");
            return users.ToDictionary(u => u.UserId, _ => false, StringComparer.OrdinalIgnoreCase);
        }

        LoggingService.Info("LIST-COMBINER",
            $"Parallel age check: {users.Count} users across {slots.Count} account(s)");

        var results = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var workQueue = new ConcurrentQueue<FileUserRecord>(users);
        int doneCount = 0;
        int total = users.Count;

        var tasks = slots.Select(slot => Task.Run(async () =>
        {
            while (workQueue.TryDequeue(out var user))
            {
                try
                {
                    var resp = await slot.Client.GetAsync($"users/{user.UserId}?apiKey={ApiKey}");

                    if (resp.StatusCode == HttpStatusCode.TooManyRequests)
                    {
                        LoggingService.Warn("LIST-COMBINER",
                            $"[{slot.Label}] 429 on {user.UserId} — re-queuing, waiting 5s");
                        workQueue.Enqueue(user);
                        await Task.Delay(5000);
                        continue;
                    }

                    if (resp.IsSuccessStatusCode)
                    {
                        var json = await resp.Content.ReadAsStringAsync();
                        var data = JObject.Parse(json);
                        var ageStatus = data["ageVerificationStatus"]?.ToString();
                        var ageVerified = data["ageVerified"]?.Value<bool>() ?? false;
                        var tags = data["tags"]?.ToObject<List<string>>() ?? [];
                        var badges = data["badges"]?.ToObject<List<JObject>>() ?? [];
                        var badgeIds = badges.Select(b => b["badgeId"]?.ToString() ?? "").ToList();

                        bool is18 = (ageStatus == "18+" && ageVerified)
                            || badgeIds.Any(b => b.Contains("age_verification", StringComparison.OrdinalIgnoreCase))
                            || tags.Any(t => t.Contains("age_verified", StringComparison.OrdinalIgnoreCase));

                        results[user.UserId] = is18;
                    }
                    else
                    {
                        results[user.UserId] = false;
                    }

                    int done = Interlocked.Increment(ref doneCount);
                    if (done % 5 == 0 || done == total)
                    {
                        int pct = done * 100 / total;
                        _ = Application.Current.Dispatcher.BeginInvoke(() =>
                            StatusMessage = $"18+ check: {done}/{total} ({pct}%) — {slots.Count} account(s) running");
                    }

                    // ~1 second per request per slot — respectful toward VRChat's rate limits
                    await Task.Delay(1000);
                }
                catch (Exception ex)
                {
                    LoggingService.Warn("LIST-COMBINER", $"[{slot.Label}] Exception on {user.UserId}: {ex.Message}");
                    results[user.UserId] = false;
                    Interlocked.Increment(ref doneCount);
                }
            }
        })).ToList();

        await Task.WhenAll(tasks);

        foreach (var slot in slots)
            slot.Client.Dispose();

        return new Dictionary<string, bool>(results, StringComparer.OrdinalIgnoreCase);
    }

    private static (HttpClient Client, string Label) BuildClient(
        string authCookie, string? twoFactor, string label, string baseUrl)
    {
        var jar = new CookieContainer();
        var uri = new Uri(baseUrl);
        jar.Add(uri, new Cookie("auth", authCookie, "/", ".vrchat.cloud"));
        if (!string.IsNullOrEmpty(twoFactor))
            jar.Add(uri, new Cookie("twoFactorAuth", twoFactor, "/", ".vrchat.cloud"));

        var handler = new HttpClientHandler
        {
            CookieContainer = jar,
            UseCookies = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        var client = new HttpClient(handler) { BaseAddress = uri };
        client.DefaultRequestHeaders.Add("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.Add("Accept", "application/json");
        return (client, label);
    }

    // JSON parsing — handles all list formats output by the scraper, VRCX, and existing tools
    private static List<FileUserRecord> ParseJsonFile(string path)
    {
        var content = File.ReadAllText(path, System.Text.Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(content)) return [];
        var token = JToken.Parse(content);
        var results = new List<FileUserRecord>();
        ExtractUsers(token, results);
        return results;
    }

    private static void ExtractUsers(JToken token, List<FileUserRecord> results)
    {
        if (token is JArray arr)
        {
            foreach (var item in arr)
            {
                if (item is JObject obj)
                {
                    // Format: {UserId, DisplayName} or {userId, user: {displayName}} or {user: {id, displayName}}
                    string? uid = PickValue(obj, "UserId", "userId", "user_id", "usr_id", "usr", "id");
                    string? name = PickValue(obj, "DisplayName", "displayName", "display_name", "$displayName", "name");

                    if (uid == null && obj["user"] is JObject nested)
                    {
                        uid ??= PickValue(nested, "id", "userId", "user_id");
                        name ??= PickValue(nested, "displayName", "display_name", "name");
                    }

                    if (!string.IsNullOrWhiteSpace(uid))
                        results.Add(new FileUserRecord { UserId = uid.Trim(), DisplayName = name?.Trim() ?? "" });
                }
                else if (item.Type == JTokenType.String)
                {
                    var s = item.ToString().Trim();
                    if (!string.IsNullOrEmpty(s))
                        results.Add(new FileUserRecord { UserId = s });
                }
            }
        }
        else if (token is JObject root)
        {
            // Check if it's a flat {userId → displayName} dictionary
            bool isDictionary = root.Properties().All(p =>
                p.Value.Type is JTokenType.String or JTokenType.Null);

            if (isDictionary && root.HasValues)
            {
                foreach (var p in root.Properties())
                    results.Add(new FileUserRecord
                    {
                        UserId = p.Name.Trim(),
                        DisplayName = p.Value?.ToString().Trim() ?? ""
                    });
            }
            else
            {
                foreach (var p in root.Properties())
                    ExtractUsers(p.Value, results);
            }
        }
    }

    private static string? PickValue(JObject obj, params string[] keys)
    {
        foreach (var key in keys)
        {
            var prop = obj.Properties().FirstOrDefault(p =>
                p.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (prop is { Value: { } v } && v.Type is not JTokenType.Object and not JTokenType.Array)
                return v.ToString();
        }
        return null;
    }
}
