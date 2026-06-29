using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;
using VRCGroupTools.Services;
using VRCGroupTools.Data;

namespace VRCGroupTools.ViewModels;

public partial class VrcxDumperViewModel : ObservableObject
{
    private readonly IGroupInviteQueueService _groupInviteQueue;
    private readonly IVRChatApiService _apiService;
    private readonly IDatabaseService _dbService;
    private readonly ICacheService _cacheService;
    private readonly IExportService _exportService;
    private readonly string _dumpFilePath;

    [ObservableProperty]
    private int _totalStoredUsers;

    [ObservableProperty]
    private int _amountToQueue = 100;

    [ObservableProperty]
    private int _selectedMaxAgeIndex = 4; // Default to 6 Months

    [ObservableProperty]
    private bool _only18Plus = true;


    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _statusMessage = "Ready to dump VRCX data.";

    public int QueuedInvitesCount => _groupInviteQueue.QueuedCount;

    public VrcxDumperViewModel(IGroupInviteQueueService groupInviteQueue, IVRChatApiService apiService, IDatabaseService dbService, ICacheService cacheService, IExportService exportService)
    {
        _groupInviteQueue = groupInviteQueue;
        _apiService = apiService;
        _dbService = dbService;
        _cacheService = cacheService;
        _exportService = exportService;

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appFolder = Path.Combine(localAppData, "VRCGroupTools");
        Directory.CreateDirectory(appFolder);
        _dumpFilePath = Path.Combine(appFolder, "vrcx_dump.csv");

        if (_groupInviteQueue is ObservableObject queueObservable)
            queueObservable.PropertyChanged += OnQueuePropertyChanged;

        LoadDumpStats();
    }

    private void OnQueuePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null) return;
        
        dispatcher.InvokeAsync(() => 
        {
            if (e.PropertyName == nameof(GroupInviteQueueService.QueuedCount))
            {
                OnPropertyChanged(nameof(QueuedInvitesCount));
            }
            else if (e.PropertyName == nameof(GroupInviteQueueService.CurrentDisplay) ||
                     e.PropertyName == nameof(GroupInviteQueueService.IsPaused))
            {
                OnPropertyChanged(nameof(CurrentQueueInviteDisplay));
                OnPropertyChanged(nameof(CurrentQueueInviteForeground));
            }
        });
    }

    public string CurrentQueueInviteDisplay
    {
        get
        {
            if (_groupInviteQueue.IsPaused) return "⏸ Queue is paused";
            if (_groupInviteQueue.CurrentDisplay != null)
                return $"Inviting: {_groupInviteQueue.CurrentDisplay}";
            if (_groupInviteQueue.QueuedCount > 0)
                return "Waiting to process...";
            return "Queue empty";
        }
    }

    public string CurrentQueueInviteForeground
    {
        get
        {
            if (_groupInviteQueue.IsPaused) return "#FFC107"; // Amber
            if (_groupInviteQueue.CurrentDisplay != null) return "#4CAF50"; // Green
            if (_groupInviteQueue.QueuedCount > 0) return "#7C4DFF"; // Purple
            return "#666666"; // Gray
        }
    }

    [RelayCommand]
    private async Task PauseInvitesAsync() => await _groupInviteQueue.Pause();

    [RelayCommand]
    private void ResumeInvites() => _groupInviteQueue.Resume();

    [RelayCommand]
    private async Task StopInvitesAsync() => await _groupInviteQueue.StopAsync(clearQueue: true);

    private void LoadDumpStats()
    {
        if (!File.Exists(_dumpFilePath))
        {
            TotalStoredUsers = 0;
            return;
        }

        try
        {
            // Count lines - 1 for header
            var lineCount = File.ReadLines(_dumpFilePath).Count();
            TotalStoredUsers = Math.Max(0, lineCount - 1);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error reading dump file: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ClearDumpedUsers()
    {
        if (!File.Exists(_dumpFilePath) || TotalStoredUsers == 0)
        {
            MessageBox.Show("No users stored.", "No Data", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var result = MessageBox.Show($"Are you sure you want to clear all {TotalStoredUsers} dumped users?", "Clear Dumped Users", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result == MessageBoxResult.Yes)
        {
            try
            {
                File.Delete(_dumpFilePath);
                TotalStoredUsers = 0;
                StatusMessage = "Dumped users cleared.";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Error clearing dump file: {ex.Message}";
            }
        }
    }

    [RelayCommand]
    private async Task DumpFromVrcxAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        StatusMessage = "Connecting to VRCX database...";

        try
        {
            await Task.Run(() =>
            {
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                var dbPath = Path.Combine(appData, "VRCX", "VRCX.sqlite3");

                if (!File.Exists(dbPath))
                {
                    Application.Current.Dispatcher.Invoke(() =>
                        MessageBox.Show("VRCX database not found. Ensure VRCX is installed.", "Error", MessageBoxButton.OK, MessageBoxImage.Error));
                    return;
                }

                var existingUsers = new HashSet<string>();
                if (File.Exists(_dumpFilePath))
                {
                    var lines = File.ReadAllLines(_dumpFilePath).Skip(1);
                    foreach (var line in lines)
                    {
                        var parts = line.Split(',');
                        if (parts.Length > 0)
                        {
                            existingUsers.Add(parts[0].Trim('"'));
                        }
                    }
                }

                using var connection = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly");
                connection.Open();

                string havingClause = "";
                if (SelectedMaxAgeIndex > 0)
                {
                    string modifier = SelectedMaxAgeIndex switch
                    {
                        1 => "'-5 minutes'",
                        2 => "'-1 month'",
                        3 => "'-3 months'",
                        4 => "'-6 months'",
                        5 => "'-1 year'",
                        _ => "'-6 months'"
                    };
                    havingClause = $"HAVING last_seen >= datetime('now', {modifier})";
                }

                var command = connection.CreateCommand();
                command.CommandText = $@"
                    SELECT user_id, display_name, MAX(created_at) as last_seen
                    FROM gamelog_join_leave 
                    WHERE type = 'OnPlayerLeft' 
                      AND user_id IS NOT NULL 
                      AND user_id != ''
                    GROUP BY user_id, display_name
                    {havingClause}
                    ORDER BY last_seen DESC;";

                var newUsers = new List<string>();
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    string userId = reader.GetString(0);
                    if (!existingUsers.Contains(userId))
                    {
                        string displayName = reader.GetString(1).Replace("\"", "\"\"");
                        string lastSeen = reader.GetString(2);
                        newUsers.Add($"\"{userId}\",\"{displayName}\",\"{lastSeen}\"");
                    }
                }

                bool writeHeader = !File.Exists(_dumpFilePath);
                using (var writer = new StreamWriter(_dumpFilePath, append: true))
                {
                    if (writeHeader) writer.WriteLine("UserId,DisplayName,LastSeen");
                    foreach (var user in newUsers)
                    {
                        writer.WriteLine(user);
                    }
                }

                Application.Current.Dispatcher.Invoke(() =>
                {
                    StatusMessage = $"Dump complete. Added {newUsers.Count} new users.";
                    LoadDumpStats();
                });
            });
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error dumping data: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    private async Task<List<System.Net.Http.HttpClient>> GetBurstClientsAsync()
    {
        var burstClients = new List<System.Net.Http.HttpClient>();
        try
        {
            var registry = await _cacheService.LoadAsync<VrChatAccountRegistry>(VrChatAccountRegistry.CacheKey);
            if (registry != null)
            {
                foreach (var account in registry.Accounts)
                {
                    if (string.IsNullOrWhiteSpace(account.UserId)) continue;

                    var session = await _cacheService.LoadAsync<CachedSession>(VrChatAccountStorageKeys.SessionFor(account.UserId));
                    if (session != null && !string.IsNullOrEmpty(session.AuthCookie))
                    {
                        var handler = new System.Net.Http.HttpClientHandler { UseCookies = false };
                        var client = new System.Net.Http.HttpClient(handler) { BaseAddress = new Uri("https://api.vrchat.cloud/api/1/") };
                        client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
                        
                        var cookies = new List<string> { $"auth={session.AuthCookie}" };
                        if (!string.IsNullOrEmpty(session.TwoFactorAuth)) cookies.Add($"twoFactorAuth={session.TwoFactorAuth}");
                        
                        client.DefaultRequestHeaders.Add("Cookie", string.Join("; ", cookies));
                        
                        burstClients.Add(client);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LoggingService.Warn("VRCX-DUMPER", $"Could not load multi-account burst clients — will fall back to primary account. Reason: {ex.Message}");
        }
        return burstClients;
    }

    [RelayCommand]
    private async Task QueueUsersAsync()
    {
        if (IsLoading) return;

        if (AmountToQueue <= 0)
        {
            MessageBox.Show("Please specify an amount greater than 0.", "Invalid Amount", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var groupId = _apiService.CurrentGroupId;
        if (string.IsNullOrEmpty(groupId))
        {
            MessageBox.Show("No group configured. Please set up a group first.", "No Group", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!File.Exists(_dumpFilePath) || TotalStoredUsers == 0)
        {
            MessageBox.Show("No users stored. Please dump from VRCX first.", "No Data", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        IsLoading = true;
        StatusMessage = $"Queueing {AmountToQueue} users...";

        try
        {
            await Task.Run(async () =>
            {
                var allLines = File.ReadAllLines(_dumpFilePath).ToList();
                if (allLines.Count <= 1) return; // Only header

                var header = allLines[0];
                var dataLines = allLines.Skip(1)
                    .OrderByDescending(line =>
                    {
                        var parts = line.Split("\",\"");
                        if (parts.Length >= 3)
                        {
                            return parts[2].TrimEnd('"');
                        }
                        return string.Empty;
                    })
                    .ToList();

                var toQueueLines = dataLines.Take(AmountToQueue).ToList();
                var remainingLines = dataLines.Skip(AmountToQueue).ToList();

                Application.Current.Dispatcher.Invoke(() => StatusMessage = "Loading previous invite data...");
                var attemptedUserIds = await _dbService.GetInviteAttemptedUserIdsAsync(groupId);

                var usersToQueue = new List<(string UserId, string DisplayName)>();
                var usersToCheck18Plus = new List<(string UserId, string DisplayName)>();

                int alreadyQueuedCount = 0;
                int alreadyInvitedCount = 0;
                int alreadyInGroupCount = 0;
                int not18PlusCount = 0;
                int apiErrorCount = 0;

                // Snapshot filter settings for this run
                bool check18Plus = Only18Plus;

                foreach (var line in toQueueLines)
                {
                    var parts = line.Split("\",\"");
                    if (parts.Length >= 2)
                    {
                        string userId = parts[0].TrimStart('"');
                        string displayName = parts[1];

                        if (_groupInviteQueue.IsUserQueued(groupId, userId))
                        {
                            alreadyQueuedCount++;
                            continue;
                        }

                        if (attemptedUserIds.Contains(userId))
                        {
                            alreadyInvitedCount++;
                            continue;
                        }

                        var alreadyInGroup = await _dbService.IsUserAlreadyInGroupCacheAsync(groupId, userId);
                        if (alreadyInGroup)
                        {
                            alreadyInGroupCount++;
                            continue;
                        }

                        if (check18Plus)
                        {
                            usersToCheck18Plus.Add((userId, displayName));
                        }
                        else
                        {
                            usersToQueue.Add((userId, displayName));
                        }
                    }
                }

                if (check18Plus && usersToCheck18Plus.Count > 0)
                {
                    Application.Current.Dispatcher.Invoke(() => StatusMessage = "Loading burst accounts for user checks...");
                    var burstClients = await GetBurstClientsAsync();
                    
                    if (burstClients.Count == 0)
                    {
                        int checkedCount = 0;
                        foreach (var u in usersToCheck18Plus)
                        {
                            checkedCount++;
                            Application.Current.Dispatcher.Invoke(() => StatusMessage = $"Checking user {u.DisplayName} ({checkedCount}/{usersToCheck18Plus.Count})...");
                            try
                            {
                                var userDetails = await _apiService.GetUserAsync(u.UserId);
                                if (userDetails != null)
                                {
                                    if (!userDetails.IsAgeVerified)
                                    {
                                        not18PlusCount++;
                                        await _dbService.SaveInviteAttemptAsync(groupId, u.UserId, u.DisplayName, false, "Not 18+");
                                        continue;
                                    }
                                    usersToQueue.Add(u);
                                }
                                else
                                {
                                    apiErrorCount++;
                                }
                            }
                            catch
                            {
                                apiErrorCount++;
                            }
                        }
                    }
                    else
                    {
                        var validUsers = new System.Collections.Concurrent.ConcurrentBag<(string UserId, string DisplayName)>();
                        int checkedCountLocal = 0;
                        int not18CountLocal = 0;
                        int errorCountLocal = 0;

                        var chunkCount = burstClients.Count;
                        var chunkSize = (int)Math.Ceiling((double)usersToCheck18Plus.Count / chunkCount);
                        var tasks = new List<Task>();

                        for (int i = 0; i < chunkCount; i++)
                        {
                            var chunk = usersToCheck18Plus.Skip(i * chunkSize).Take(chunkSize).ToList();
                            if (chunk.Count == 0) continue;

                            var client = burstClients[i];
                            tasks.Add(Task.Run(async () =>
                            {
                                foreach (var u in chunk)
                                {
                                    var currentCount = System.Threading.Interlocked.Increment(ref checkedCountLocal);
                                    if (currentCount % 10 == 0 || currentCount == usersToCheck18Plus.Count)
                                    {
                                        _ = Application.Current.Dispatcher.InvokeAsync(() => 
                                            StatusMessage = $"Checking users using {chunkCount} accounts... ({currentCount}/{usersToCheck18Plus.Count})");
                                    }

                                    try
                                    {
                                        var response = await client.GetAsync($"users/{u.UserId}?apiKey=JlE5Jldo5Jibnk5O5hTx6XVqsJu4WJ26");
                                        if (response.IsSuccessStatusCode)
                                        {
                                            var raw = await response.Content.ReadAsStringAsync();
                                            var doc = System.Text.Json.JsonDocument.Parse(raw);

                                            // ── 18+ check ─────────────────────────────────────────────
                                            var ageVerificationStatus = doc.RootElement.TryGetProperty("ageVerificationStatus", out var statProp) ? statProp.GetString() : null;
                                            var ageVerified = doc.RootElement.TryGetProperty("ageVerified", out var verifiedProp) && verifiedProp.ValueKind == System.Text.Json.JsonValueKind.True;

                                            bool hasAgeVerifiedTag = false;
                                            if (doc.RootElement.TryGetProperty("tags", out var tagsProp) && tagsProp.ValueKind == System.Text.Json.JsonValueKind.Array)
                                                foreach (var tag in tagsProp.EnumerateArray())
                                                    if (tag.GetString()?.Contains("age_verified", StringComparison.OrdinalIgnoreCase) == true)
                                                    { hasAgeVerifiedTag = true; break; }

                                            bool hasAgeVerifiedBadge = false;
                                            if (doc.RootElement.TryGetProperty("badges", out var badgesProp) && badgesProp.ValueKind == System.Text.Json.JsonValueKind.Array)
                                                foreach (var badge in badgesProp.EnumerateArray())
                                                    if (badge.TryGetProperty("badgeId", out var idProp) && idProp.GetString()?.Contains("age_verification", StringComparison.OrdinalIgnoreCase) == true)
                                                    { hasAgeVerifiedBadge = true; break; }

                                            if (!((ageVerificationStatus == "18+" && ageVerified) || hasAgeVerifiedTag || hasAgeVerifiedBadge))
                                            {
                                                System.Threading.Interlocked.Increment(ref not18CountLocal);
                                                await _dbService.SaveInviteAttemptAsync(groupId, u.UserId, u.DisplayName, false, "Not 18+");
                                                await Task.Delay(150);
                                                continue;
                                            }

                                            validUsers.Add(u);
                                        }
                                        else
                                        {
                                            System.Threading.Interlocked.Increment(ref errorCountLocal);
                                        }
                                    }
                                    catch (Exception)
                                    {
                                        System.Threading.Interlocked.Increment(ref errorCountLocal);
                                    }
                                    
                                    await Task.Delay(150); // Rate limit buffer per account
                                }
                            }));
                        }

                        await Task.WhenAll(tasks);
                        foreach (var client in burstClients) client.Dispose();

                        usersToQueue.AddRange(validUsers);
                        not18PlusCount += not18CountLocal;
                        apiErrorCount += errorCountLocal;
                    }
                }

                // Export 18+ verified users if applicable
                if (check18Plus && usersToQueue.Count > 0)
                {
                    await _exportService.AppendVerifiedUsersAsync(usersToQueue);
                }

                // Enqueue
                if (usersToQueue.Count > 0)
                {
                    Application.Current.Dispatcher.Invoke(() => StatusMessage = "Queueing users...");
                    var enqueuedCount = await _groupInviteQueue.EnqueueAsync(groupId, usersToQueue);

                    // Rewrite file
                    using (var writer = new StreamWriter(_dumpFilePath, append: false))
                    {
                        writer.WriteLine(header);
                        foreach (var line in remainingLines)
                        {
                            writer.WriteLine(line);
                        }
                    }

                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        StatusMessage = $"Successfully queued {enqueuedCount} users.";
                        LoadDumpStats();
                        
                        var details = $"Successfully added {enqueuedCount} users to the invite queue.\n\n" +
                                      $"Users Checked: {toQueueLines.Count}\n" +
                                      $"Skipped (Already in Queue): {alreadyQueuedCount}\n" +
                                      $"Skipped (Already Invited): {alreadyInvitedCount}\n" +
                                      $"Skipped (Already in Group): {alreadyInGroupCount}";
                                      
                        if (check18Plus)
                            details += $"\nSkipped (Not 18+): {not18PlusCount}";
                        if (apiErrorCount > 0)
                            details += $"\nSkipped (API Error/Timeout): {apiErrorCount}";
                        
                        MessageBox.Show(details, "Queue Results", MessageBoxButton.OK, MessageBoxImage.Information);
                    });
                }
                else
                {
                    // If all were skipped, still update the file so they aren't processed again
                    using (var writer = new StreamWriter(_dumpFilePath, append: false))
                    {
                        writer.WriteLine(header);
                        foreach (var line in remainingLines)
                        {
                            writer.WriteLine(line);
                        }
                    }

                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        StatusMessage = $"Checked {toQueueLines.Count} users but none were eligible.";
                        LoadDumpStats();
                        
                        var details = $"Checked {toQueueLines.Count} users, but 0 were eligible to be queued.\n\n" +
                                      $"Skipped (Already in Queue): {alreadyQueuedCount}\n" +
                                      $"Skipped (Already Invited): {alreadyInvitedCount}\n" +
                                      $"Skipped (Already in Group): {alreadyInGroupCount}";
                                      
                        if (check18Plus)
                            details += $"\nSkipped (Not 18+): {not18PlusCount}";
                        if (apiErrorCount > 0)
                            details += $"\nSkipped (API Error/Timeout): {apiErrorCount}";
                        
                        details += "\n\nThese users have been removed from the backlog.";
                        
                        MessageBox.Show(details, "Queue Results", MessageBoxButton.OK, MessageBoxImage.Warning);
                    });
                }
            });
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error queueing users: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }
}
