using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;
using VRCGroupTools.Services;
using VRCGroupTools.Data;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace VRCGroupTools.ViewModels;

public class FileUserRecord : ObservableObject
{
    private string _userId = string.Empty;
    private string _displayName = string.Empty;
    private string _status = "Loaded";

    public string UserId
    {
        get => _userId;
        set => SetProperty(ref _userId, value);
    }

    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }

    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }
}

public partial class InviteFromFileViewModel : ObservableObject
{
    private readonly IGroupInviteQueueService _groupInviteQueue;
    private readonly IVRChatApiService _apiService;
    private readonly IDatabaseService _dbService;
    private readonly ICacheService _cacheService;
    private readonly IExportService _exportService;

    [ObservableProperty]
    private string _filePath = string.Empty;

    [ObservableProperty]
    private bool _isJsonSelected;

    [ObservableProperty]
    private bool _isSqliteSelected;

    [ObservableProperty]
    private bool _export18PlusUsers;

    [ObservableProperty]
    private ObservableCollection<string> _tablesList = new();

    [ObservableProperty]
    private string? _selectedTable;

    [ObservableProperty]
    private ObservableCollection<string> _columnsList = new();

    [ObservableProperty]
    private string? _selectedUserIdColumn;

    [ObservableProperty]
    private string? _selectedDisplayNameColumn;

    [ObservableProperty]
    private ObservableCollection<FileUserRecord> _loadedUsers = new();

    [ObservableProperty]
    private int _totalLoadedUsers;

    [ObservableProperty]
    private int _amountToQueue = 100;

    [ObservableProperty]
    private bool _isLoadingFile;

    [ObservableProperty]
    private string _statusMessage = "Select a file to load VRChat users.";

    public InviteFromFileViewModel(
        IGroupInviteQueueService groupInviteQueue,
        IVRChatApiService apiService,
        IDatabaseService dbService,
        ICacheService cacheService,
        IExportService exportService)
    {
        _groupInviteQueue = groupInviteQueue;
        _apiService = apiService;
        _dbService = dbService;
        _cacheService = cacheService;
        _exportService = exportService;

        _ = InitializeAsync();
    }

    public async Task InitializeAsync()
    {
        try
        {
            var savedUsers = await _cacheService.LoadAsync<List<FileUserRecord>>("InviteFromFile_LocalCopy");
            if (savedUsers != null && savedUsers.Count > 0)
            {
                Application.Current.Dispatcher.Invoke(() => 
                {
                    LoadedUsers = new ObservableCollection<FileUserRecord>(savedUsers);
                    TotalLoadedUsers = LoadedUsers.Count;
                    StatusMessage = $"Restored {TotalLoadedUsers} users from persistent local copy.";
                });
            }
        }
        catch (Exception ex)
        {
            LoggingService.Warn("INVITE-FILE", $"Could not restore previous user list from local cache — starting with an empty list. Reason: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task ClearLocalCopyAsync()
    {
        LoadedUsers.Clear();
        TotalLoadedUsers = 0;
        await _cacheService.DeleteAsync("InviteFromFile_LocalCopy");
        StatusMessage = "Cleared persistent local copy.";
    }

    partial void OnSelectedTableChanged(string? value)
    {
        LoadColumnsForTable(value);
    }

    [RelayCommand]
    private void BrowseFile()
    {
        var openFileDialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Supported Files (*.json;*.db;*.sqlite;*.sqlite3)|*.json;*.db;*.sqlite;*.sqlite3|JSON Files (*.json)|*.json|SQLite Databases (*.db;*.sqlite;*.sqlite3)|*.db;*.sqlite;*.sqlite3|All Files (*.*)|*.*",
            Title = "Select VRChat Users File"
        };

        if (openFileDialog.ShowDialog() == true)
        {
            FilePath = openFileDialog.FileName;
            var ext = Path.GetExtension(FilePath).ToLowerInvariant();

            IsJsonSelected = ext == ".json";
            IsSqliteSelected = ext == ".db" || ext == ".sqlite" || ext == ".sqlite3";

            LoadedUsers.Clear();
            TotalLoadedUsers = 0;
            TablesList.Clear();
            ColumnsList.Clear();
            SelectedTable = null;
            SelectedUserIdColumn = null;
            SelectedDisplayNameColumn = null;

            if (IsSqliteSelected)
            {
                LoadSqliteTables(FilePath);
            }
            else if (IsJsonSelected)
            {
                StatusMessage = "JSON file detected. Click 'Load Users' to read the file.";
            }
            else
            {
                StatusMessage = "Unrecognized file format. Only JSON and SQLite databases are officially supported.";
            }
        }
    }

    private void LoadSqliteTables(string path)
    {
        try
        {
            using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly");
            connection.Open();

            using var command = connection.CreateCommand();
            command.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%';";

            var tables = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                tables.Add(reader.GetString(0));
            }

            TablesList.Clear();
            foreach (var t in tables)
            {
                TablesList.Add(t);
            }

            // Pre-select a default/best match table
            var defaultTable = TablesList.FirstOrDefault(t =>
                t.Equals("gamelog_join_leave", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("users", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("db_users", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("friends", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("members", StringComparison.OrdinalIgnoreCase));

            if (defaultTable != null)
            {
                SelectedTable = defaultTable;
            }
            else if (TablesList.Count > 0)
            {
                SelectedTable = TablesList[0];
            }

            StatusMessage = $"SQLite database connected. Found {TablesList.Count} tables.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error connecting to SQLite database: {ex.Message}";
        }
    }

    private void LoadColumnsForTable(string? tableName)
    {
        ColumnsList.Clear();
        SelectedUserIdColumn = null;
        SelectedDisplayNameColumn = null;

        if (string.IsNullOrWhiteSpace(tableName) || !File.Exists(FilePath)) return;

        try
        {
            using var connection = new SqliteConnection($"Data Source={FilePath};Mode=ReadOnly");
            connection.Open();

            using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA table_info(\"{tableName.Replace("\"", "\"\"")}\");";

            var columns = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                columns.Add(reader.GetString(1));
            }

            foreach (var c in columns)
            {
                ColumnsList.Add(c);
            }

            // Try to auto-select columns based on name matches
            var userIdCol = ColumnsList.FirstOrDefault(c =>
                c.Equals("user_id", StringComparison.OrdinalIgnoreCase) ||
                c.Equals("userid", StringComparison.OrdinalIgnoreCase) ||
                c.Equals("id", StringComparison.OrdinalIgnoreCase) ||
                c.Equals("usr_id", StringComparison.OrdinalIgnoreCase));

            if (userIdCol != null)
            {
                SelectedUserIdColumn = userIdCol;
            }
            else if (ColumnsList.Count > 0)
            {
                SelectedUserIdColumn = ColumnsList[0];
            }

            var displayNameCol = ColumnsList.FirstOrDefault(c =>
                c.Equals("display_name", StringComparison.OrdinalIgnoreCase) ||
                c.Equals("displayname", StringComparison.OrdinalIgnoreCase) ||
                c.Equals("name", StringComparison.OrdinalIgnoreCase) ||
                c.Equals("username", StringComparison.OrdinalIgnoreCase) ||
                c.Equals("user_name", StringComparison.OrdinalIgnoreCase));

            if (displayNameCol != null)
            {
                SelectedDisplayNameColumn = displayNameCol;
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error reading columns for table '{tableName}': {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task LoadUsersAsync()
    {
        if (string.IsNullOrWhiteSpace(FilePath) || !File.Exists(FilePath))
        {
            StatusMessage = "Please select a valid file first.";
            return;
        }

        IsLoadingFile = true;
        StatusMessage = "Loading users from file...";
        LoadedUsers.Clear();
        TotalLoadedUsers = 0;

        try
        {
            var parsedList = await Task.Run(() =>
            {
                if (IsJsonSelected)
                {
                    return ParseJsonFile(FilePath);
                }
                else if (IsSqliteSelected)
                {
                    return LoadSqliteUsers(FilePath, SelectedTable, SelectedUserIdColumn, SelectedDisplayNameColumn);
                }
                return new List<FileUserRecord>();
            });

            LoadedUsers = new ObservableCollection<FileUserRecord>(parsedList);
            TotalLoadedUsers = LoadedUsers.Count;
            
            // Save to persistent local copy
            await _cacheService.SaveAsync("InviteFromFile_LocalCopy", parsedList);
            
            StatusMessage = $"Successfully loaded and saved {TotalLoadedUsers} users locally.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error loading users: {ex.Message}";
        }
        finally
        {
            IsLoadingFile = false;
        }
    }

    private List<FileUserRecord> ParseJsonFile(string path)
    {
        var results = new List<FileUserRecord>();
        var content = File.ReadAllText(path);

        if (string.IsNullOrWhiteSpace(content)) return results;

        var token = JToken.Parse(content);
        ExtractUsersFromJToken(token, results);

        return results;
    }

    private void ExtractUsersFromJToken(JToken token, List<FileUserRecord> results)
    {
        if (token == null) return;

        if (token.Type == JTokenType.Array)
        {
            foreach (var item in token.Children())
            {
                if (item.Type == JTokenType.Object)
                {
                    var obj = (JObject)item;
                    var userId = FindStringValueByKeys(obj, new[] { "userid", "user_id", "id", "usr_id", "usr" });
                    var displayName = FindStringValueByKeys(obj, new[] { "displayname", "display_name", "name", "username", "user_name" });

                    if (!string.IsNullOrWhiteSpace(userId))
                    {
                        results.Add(new FileUserRecord { UserId = userId.Trim(), DisplayName = displayName?.Trim() ?? string.Empty });
                    }
                }
                else if (item.Type == JTokenType.String)
                {
                    var userId = item.ToString();
                    if (!string.IsNullOrWhiteSpace(userId))
                    {
                        results.Add(new FileUserRecord { UserId = userId.Trim(), DisplayName = string.Empty });
                    }
                }
            }
        }
        else if (token.Type == JTokenType.Object)
        {
            var obj = (JObject)token;

            // Check if it is a dictionary/map of userId -> displayName
            bool isDictionaryMap = true;
            foreach (var prop in obj.Properties())
            {
                // Accept any non-empty keys (can be legacy or standard usr_ prefix)
                if (string.IsNullOrWhiteSpace(prop.Name) || (prop.Value.Type != JTokenType.String && prop.Value.Type != JTokenType.Null))
                {
                    isDictionaryMap = false;
                    break;
                }
            }

            if (isDictionaryMap && obj.Properties().Any())
            {
                foreach (var prop in obj.Properties())
                {
                    results.Add(new FileUserRecord
                    {
                        UserId = prop.Name.Trim(),
                        DisplayName = prop.Value?.ToString().Trim() ?? string.Empty
                    });
                }
            }
            else
            {
                // Fallback: search recursively for arrays/objects
                foreach (var prop in obj.Properties())
                {
                    ExtractUsersFromJToken(prop.Value, results);
                }
            }
        }
    }

    private string? FindStringValueByKeys(JObject obj, string[] keys)
    {
        foreach (var key in keys)
        {
            var prop = obj.Properties().FirstOrDefault(p => 
                p.Name.Equals(key, StringComparison.OrdinalIgnoreCase) ||
                p.Name.Equals("$" + key, StringComparison.OrdinalIgnoreCase));

            if (prop != null && prop.Value != null && prop.Value.Type != JTokenType.Object && prop.Value.Type != JTokenType.Array)
            {
                return prop.Value.ToString();
            }
        }

        // Try inside nested "user" object if present
        var userProp = obj.Properties().FirstOrDefault(p => p.Name.Equals("user", StringComparison.OrdinalIgnoreCase));
        if (userProp != null && userProp.Value != null && userProp.Value.Type == JTokenType.Object)
        {
            var userObj = (JObject)userProp.Value;
            foreach (var key in keys)
            {
                var prop = userObj.Properties().FirstOrDefault(p => 
                    p.Name.Equals(key, StringComparison.OrdinalIgnoreCase) ||
                    p.Name.Equals("$" + key, StringComparison.OrdinalIgnoreCase));

                if (prop != null && prop.Value != null && prop.Value.Type != JTokenType.Object && prop.Value.Type != JTokenType.Array)
                {
                    return prop.Value.ToString();
                }
            }
        }

        return null;
    }

    private List<FileUserRecord> LoadSqliteUsers(string path, string? table, string? userIdCol, string? displayNameCol)
    {
        var results = new List<FileUserRecord>();
        if (string.IsNullOrWhiteSpace(table) || string.IsNullOrWhiteSpace(userIdCol))
        {
            return results;
        }

        using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly");
        connection.Open();

        using var command = connection.CreateCommand();
        string escTable = $"\"{table.Replace("\"", "\"\"")}\"";
        string escUserId = $"\"{userIdCol.Replace("\"", "\"\"")}\"";

        if (!string.IsNullOrWhiteSpace(displayNameCol))
        {
            string escDisplayName = $"\"{displayNameCol.Replace("\"", "\"\"")}\"";
            command.CommandText = $"SELECT {escUserId}, {escDisplayName} FROM {escTable} WHERE {escUserId} IS NOT NULL AND {escUserId} != '';";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                string userId = reader.GetString(0);
                string displayName = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                results.Add(new FileUserRecord { UserId = userId.Trim(), DisplayName = displayName.Trim() });
            }
        }
        else
        {
            command.CommandText = $"SELECT {escUserId} FROM {escTable} WHERE {escUserId} IS NOT NULL AND {escUserId} != '';";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                string userId = reader.GetString(0);
                results.Add(new FileUserRecord { UserId = userId.Trim(), DisplayName = string.Empty });
            }
        }

        return results;
    }

    [RelayCommand]
    private async Task QueueDirectAsync()
    {
        await QueueUsersInternalAsync(ageCheck: false);
    }

    [RelayCommand]
    private async Task QueueWithAgeCheckAsync()
    {
        await QueueUsersInternalAsync(ageCheck: true);
    }

    private async Task QueueUsersInternalAsync(bool ageCheck)
    {
        if (IsLoadingFile) return;

        if (AmountToQueue <= 0)
        {
            MessageBox.Show("Please specify a queue amount greater than 0.", "Invalid Amount", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var groupId = _apiService.CurrentGroupId;
        if (string.IsNullOrEmpty(groupId))
        {
            MessageBox.Show("No group configured. Please set up a group first.", "No Group", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var unqueuedUsers = LoadedUsers.Where(u => u.Status == "Loaded" || u.Status == "Failed").ToList();
        if (unqueuedUsers.Count == 0)
        {
            MessageBox.Show("No users available to queue. Ensure users are loaded and have 'Loaded' status.", "No Data", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        IsLoadingFile = true;
        StatusMessage = ageCheck ? "Starting age checks and queueing users..." : "Queueing users...";

        try
        {
            var toQueue = unqueuedUsers.Take(AmountToQueue).ToList();
            var usersToQueue = new List<(string UserId, string DisplayName)>();

            await Task.Run(async () =>
            {
                var attemptedUserIds = await _dbService.GetInviteAttemptedUserIdsAsync(groupId);

                int alreadyQueuedCount = 0;
                int alreadyInvitedCount = 0;
                int alreadyInGroupCount = 0;
                int not18PlusCount = 0;
                int apiErrorCount = 0;

                var fastPassedUsers = new List<FileUserRecord>();

                // PASS 1: Local Checks
                Application.Current.Dispatcher.Invoke(() => StatusMessage = "Performing local checks...");
                foreach (var user in toQueue)
                {
                    // 1. Check if user is already in the queue
                    if (_groupInviteQueue.IsUserQueued(groupId, user.UserId))
                    {
                        alreadyQueuedCount++;
                        _ = Application.Current.Dispatcher.InvokeAsync(() => user.Status = "Skipped (In Queue)");
                        continue;
                    }

                    // 2. Check if user has already been invited/attempted
                    if (attemptedUserIds.Contains(user.UserId))
                    {
                        alreadyInvitedCount++;
                        _ = Application.Current.Dispatcher.InvokeAsync(() => user.Status = "Skipped (Invited)");
                        continue;
                    }

                    // 3. Check if user is already in the group
                    var alreadyInGroup = await _dbService.IsUserAlreadyInGroupCacheAsync(groupId, user.UserId);
                    if (alreadyInGroup)
                    {
                        alreadyInGroupCount++;
                        _ = Application.Current.Dispatcher.InvokeAsync(() => user.Status = "Skipped (In Group)");
                        continue;
                    }

                    fastPassedUsers.Add(user);
                }

                // PASS 2: Age Check
                int processed = 0;
                foreach (var user in fastPassedUsers)
                {
                    processed++;
                    if (ageCheck)
                    {
                        if (processed % 10 == 0 || processed == fastPassedUsers.Count)
                        {
                            var index = processed;
                            var total = fastPassedUsers.Count;
                            _ = Application.Current.Dispatcher.InvokeAsync(() =>
                                StatusMessage = $"Checking 18+ status for {user.DisplayName} ({index}/{total})...");
                        }

                        try
                        {
                            var userDetails = await _apiService.GetUserAsync(user.UserId);
                            if (userDetails == null || !userDetails.IsAgeVerified)
                            {
                                not18PlusCount++;
                                _ = Application.Current.Dispatcher.InvokeAsync(() => user.Status = "Skipped (Not 18+)");
                                await _dbService.SaveInviteAttemptAsync(groupId, user.UserId, user.DisplayName, false, "Not 18+");
                                continue; // Skip this user
                            }
                        }
                        catch (Exception ex)
                        {
                            LoggingService.Warn("INVITE-FILE", $"Age verification check failed for user {user.UserId} — skipping that user. Reason: {ex.Message}");
                            apiErrorCount++;
                            _ = Application.Current.Dispatcher.InvokeAsync(() => user.Status = "Failed Check");
                            continue; // Skip on error
                        }
                    }

                    usersToQueue.Add((user.UserId, user.DisplayName));
                }

                // Export 18+ valid users if checked
                if (ageCheck && Export18PlusUsers && usersToQueue.Count > 0)
                {
                    await _exportService.AppendVerifiedUsersAsync(usersToQueue);
                }

                if (usersToQueue.Count > 0)
                {
                    Application.Current.Dispatcher.Invoke(() => StatusMessage = "Adding users to the invite queue...");
                    var enqueuedCount = await _groupInviteQueue.EnqueueAsync(groupId, usersToQueue);

                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        foreach (var u in toQueue)
                        {
                            if (usersToQueue.Any(q => q.UserId == u.UserId))
                            {
                                u.Status = "Queued";
                            }
                        }
                        StatusMessage = $"Successfully queued {enqueuedCount} users. Skipped {toQueue.Count - enqueuedCount} users.";

                        var details = $"Successfully added {enqueuedCount} users to the invite queue.\n\n" +
                                      $"Users Checked: {toQueue.Count}\n" +
                                      $"Skipped (Already in Queue): {alreadyQueuedCount}\n" +
                                      $"Skipped (Already Invited): {alreadyInvitedCount}\n" +
                                      $"Skipped (Already in Group): {alreadyInGroupCount}";
                                      
                        if (ageCheck)
                            details += $"\nSkipped (Not 18+): {not18PlusCount}";
                        if (apiErrorCount > 0)
                            details += $"\nSkipped (API Error/Timeout): {apiErrorCount}";
                        
                        MessageBox.Show(details, "Queue Results", MessageBoxButton.OK, MessageBoxImage.Information);
                    });
                }
                else
                {
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        StatusMessage = $"Checked {toQueue.Count} users but none were eligible.";

                        var details = $"Checked {toQueue.Count} users, but 0 were eligible to be queued.\n\n" +
                                      $"Skipped (Already in Queue): {alreadyQueuedCount}\n" +
                                      $"Skipped (Already Invited): {alreadyInvitedCount}\n" +
                                      $"Skipped (Already in Group): {alreadyInGroupCount}";
                                      
                        if (ageCheck)
                            details += $"\nSkipped (Not 18+): {not18PlusCount}";
                        if (apiErrorCount > 0)
                            details += $"\nSkipped (API Error/Timeout): {apiErrorCount}";
                        
                        MessageBox.Show(details, "Queue Results", MessageBoxButton.OK, MessageBoxImage.Warning);
                    });
                }
            });

            // Remove processed users from the list and update local copy
            foreach (var u in toQueue)
            {
                LoadedUsers.Remove(u);
            }
            TotalLoadedUsers = LoadedUsers.Count;
            await _cacheService.SaveAsync("InviteFromFile_LocalCopy", LoadedUsers.ToList());
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error queueing users: {ex.Message}";
        }
        finally
        {
            IsLoadingFile = false;
        }
    }
}
