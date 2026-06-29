using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using VRCGroupTools.Models;
using VRCGroupTools.Services;

namespace VRCGroupTools.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly IVRChatApiService _apiService;
    private readonly ICacheService _cacheService;
    private readonly LoginViewModel _loginViewModel;

    [ObservableProperty]
    private string _welcomeMessage = "Welcome!";

    [ObservableProperty]
    private string? _userProfilePicUrl;

    [ObservableProperty]
    private string _groupId = "";

    [ObservableProperty]
    private ObservableCollection<GroupConfiguration> _managedGroups = [];

    [ObservableProperty]
    private GroupConfiguration? _selectedGroup;

    [ObservableProperty]
    private bool _isAddingNewGroup;

    [ObservableProperty]
    private string _newGroupId = "";

    [ObservableProperty]
    private string _newGroupName = "";

    [ObservableProperty]
    private bool _isDiscoveringGroups;

    [ObservableProperty]
    private string _currentModule = "GroupInfo";

    [ObservableProperty]
    private GroupInfoViewModel? _groupInfoVM;

    [ObservableProperty]
    private InviterHubViewModel? _inviterHubVM;

    [ObservableProperty]
    private GroupJoinRequestsViewModel? _groupJoinRequestsVM;

    [ObservableProperty]
    private GroupJoinerViewModel? _groupJoinerVM;

    [ObservableProperty]
    private MultiAcceptViewModel? _multiAcceptVM;

    [ObservableProperty]
    private ReportHubViewModel? _reportHubVM;

    [ObservableProperty]
    private FriendSpamViewModel? _friendSpamVM;

    [ObservableProperty]
    private AvatarSyncViewModel? _avatarSyncVM;

    [ObservableProperty]
    private AccountManagementViewModel? _accountManagementVM;

    [ObservableProperty]
    private bool _isAccountsPopupOpen;

    [ObservableProperty]
    private bool _isDebugMode = true;

    partial void OnIsDebugModeChanged(bool value)
    {
        LoggingService.SetDebugMode(value);
        _ = _cacheService.SaveAsync("settings_debug_mode", value);
    }

    [ObservableProperty]
    private string _apiStatusText = "Checking Status...";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ApiStatusColor))]
    private string _apiStatusIndicator = "unknown";

    public string ApiStatusColor => ApiStatusIndicator switch
    {
        "none" => "#4CAF50",
        "minor" => "#FFEB3B",
        "major" => "#FF9800",
        "critical" => "#F44336",
        _ => "#888888"
    };

    public string AppVersion => $"v{App.Version}";

    /// <summary>Bound from the login VM so the title bar can list saved VRChat accounts.</summary>
    public LoginViewModel AccountLogin => _loginViewModel;

    public event Action? LogoutRequested;

    public MainViewModel(
        IVRChatApiService apiService,
        ICacheService cacheService,
        LoginViewModel loginViewModel)
    {
        _apiService = apiService;
        _cacheService = cacheService;
        _loginViewModel = loginViewModel;

        WelcomeMessage = $"Welcome, {_apiService.CurrentUserDisplayName}!";
        UserProfilePicUrl = _apiService.CurrentUserProfilePicUrl;
    }


    public void Initialize()
    {
        // Load persisted debug mode (default: true if never saved)
        var savedDebug = _cacheService.LoadAsync<bool?>("settings_debug_mode").GetAwaiter().GetResult();
        IsDebugMode = savedDebug ?? true;
        LoggingService.Info("MAIN-VM", $"Debug mode: {(IsDebugMode ? "ON" : "OFF")}");

        LoggingService.Debug("MAIN-VM", "Initializing view models and restoring cached group data...");

        // Update profile info in case we just logged in via LoginWindow
        WelcomeMessage = $"Welcome, {_apiService.CurrentUserDisplayName}!";
        UserProfilePicUrl = _apiService.CurrentUserProfilePicUrl;

        GroupInfoVM = App.Services.GetRequiredService<GroupInfoViewModel>();

        InviterHubVM = App.Services.GetRequiredService<InviterHubViewModel>();
        GroupJoinRequestsVM = App.Services.GetRequiredService<GroupJoinRequestsViewModel>();
        GroupJoinerVM  = App.Services.GetRequiredService<GroupJoinerViewModel>();
        MultiAcceptVM  = App.Services.GetRequiredService<MultiAcceptViewModel>();
        ReportHubVM    = App.Services.GetRequiredService<ReportHubViewModel>();
        FriendSpamVM         = App.Services.GetRequiredService<FriendSpamViewModel>();
        AvatarSyncVM         = App.Services.GetRequiredService<AvatarSyncViewModel>();
        AccountManagementVM  = App.Services.GetRequiredService<AccountManagementViewModel>();
        _apiService.CurrentGroupId = GroupId;

        // Subscribe to join requests refresh event to update active invites count
        // Removed

        var cachedGroups = _cacheService.LoadAsync<System.Collections.Generic.List<GroupConfiguration>>("MainVM_ManagedGroups").GetAwaiter().GetResult();
        if (cachedGroups != null && cachedGroups.Count > 0)
        {
            foreach (var g in cachedGroups)
                ManagedGroups.Add(g);
        }

        var cachedGroupId = _cacheService.LoadAsync<string>("MainVM_GroupId").GetAwaiter().GetResult();
        if (!string.IsNullOrEmpty(cachedGroupId))
        {
            GroupId = cachedGroupId;
            SelectedGroup = ManagedGroups.FirstOrDefault(g => g.GroupId == GroupId);
        }

        if (!string.IsNullOrWhiteSpace(GroupId))
        {
            _ = GroupInfoVM!.RefreshCommand.ExecuteAsync(null);
        }

        _ = _loginViewModel.LoadSavedAccountsAsync();
        _ = PollApiStatusAsync();

        LoggingService.Debug("MAIN-VM", "Initialization complete — UI is ready");
    }


    partial void OnSelectedGroupChanged(GroupConfiguration? value)
    {
        if (value != null)
        {
            GroupId = value.GroupId;

            // Update API service
            _apiService.CurrentGroupId = GroupId;

            // Auto-refresh group info
            if (GroupInfoVM != null)
            {
                _ = GroupInfoVM.RefreshCommand.ExecuteAsync(null);
            }

            // Refresh join requests
            if (GroupJoinRequestsVM != null)
            {
                _ = GroupJoinRequestsVM.RefreshCommand.ExecuteAsync(null);
            }

            LoggingService.Info("MAIN-VM", $"Active group changed to: {value.GroupName} ({value.GroupId}) — refreshing group info and join requests");
            SaveStateAsync();
        }
    }

    private void SaveStateAsync()
    {
        _ = _cacheService.SaveAsync("MainVM_ManagedGroups", ManagedGroups.ToList());
        _ = _cacheService.SaveAsync("MainVM_GroupId", GroupId);
    }

    [RelayCommand]
    private void ShowAddGroupDialog()
    {
        IsAddingNewGroup = true;
        NewGroupId = "";
        NewGroupName = "";
    }

    [RelayCommand]
    private void CancelAddGroup()
    {
        IsAddingNewGroup = false;
        NewGroupId = "";
        NewGroupName = "";
    }

    [RelayCommand]
    private async Task AddNewGroupAsync()
    {
        if (string.IsNullOrWhiteSpace(NewGroupId))
        {
            return;
        }

        // Check if group already exists
        if (ManagedGroups.Any(g => g.GroupId == NewGroupId))
        {
            LoggingService.Debug("MAIN-VM", $"Group {NewGroupId} is already in the managed list — skipping duplicate add");
            return;
        }

        // Try to fetch group info from VRChat to validate and get name
        var groupInfo = await _apiService.GetGroupAsync(NewGroupId);

        var config = new GroupConfiguration
        {
            GroupId = NewGroupId,
            GroupName = groupInfo != null ? groupInfo.Name : (string.IsNullOrWhiteSpace(NewGroupName) ? "Unknown Group" : NewGroupName),
            GroupIconUrl = groupInfo?.IconUrl,
            AddedAt = DateTime.UtcNow,
            LastAccessed = DateTime.UtcNow
        };

        ManagedGroups.Add(config);
        SelectedGroup = config;


        IsAddingNewGroup = false;
        LoggingService.Success("MAIN-VM", $"Added new managed group: {config.GroupName} ({config.GroupId})");
        SaveStateAsync();
    }

    [RelayCommand]
    private void RemoveSelectedGroup()
    {
        if (SelectedGroup == null)
            return;

        var groupToRemove = SelectedGroup;
        ManagedGroups.Remove(groupToRemove);

        // Select first group if available
        SelectedGroup = ManagedGroups.FirstOrDefault();

        LoggingService.Info("MAIN-VM", $"Removed managed group: {groupToRemove.GroupName} ({groupToRemove.GroupId})");
        SaveStateAsync();
    }

    [RelayCommand]
    private async Task DiscoverMyGroupsAsync()
    {
        IsDiscoveringGroups = true;

        try
        {
            LoggingService.Info("MAIN-VM", "Starting group discovery — fetching all groups where current account is owner");

            var manageableGroups = await _apiService.GetMyManageableGroupsAsync();
            LoggingService.Debug("MAIN-VM", $"Discovery returned {manageableGroups.Count} manageable group(s)");

            if (manageableGroups.Count == 0)
            {
                LoggingService.Info("MAIN-VM", "No manageable groups found for this account");
                return;
            }

            var addedCount = 0;
            foreach (var groupInfo in manageableGroups)
            {
                LoggingService.Debug("MAIN-VM", $"Processing discovered group: {groupInfo.Name} ({groupInfo.Id})");

                // Skip if already exists
                if (ManagedGroups.Any(g => g.GroupId == groupInfo.Id))
                {
                    LoggingService.Debug("MAIN-VM", $"Group {groupInfo.Name} is already in the list — skipping");
                    continue;
                }

                var config = new GroupConfiguration
                {
                    GroupId = groupInfo.Id,
                    GroupName = groupInfo.Name,
                    GroupIconUrl = groupInfo.IconUrl,
                    AddedAt = DateTime.UtcNow,
                    LastAccessed = DateTime.UtcNow
                };

                ManagedGroups.Add(config);
                addedCount++;
                LoggingService.Debug("MAIN-VM", $"Added {groupInfo.Name} to managed group list");
            }

            LoggingService.Success("MAIN-VM", $"Group discovery complete — added {addedCount} new group(s) out of {manageableGroups.Count} found");

            if (addedCount > 0)
            {
                // Select the first one if we don't have one selected
                if (SelectedGroup == null && ManagedGroups.Count > 0)
                {
                    SelectedGroup = ManagedGroups[0];
                }
                SaveStateAsync();
            }
        }
        catch (Exception ex)
        {
            LoggingService.Error("MAIN-VM", ex, "Group discovery failed");
        }
        finally
        {
            IsDiscoveringGroups = false;
        }
    }

    [RelayCommand]
    private void SelectModule(string module)
    {
        LoggingService.Debug("MAIN-VM", $"Navigating to module: {module}");

        CurrentModule = module;

        // Initialize GroupJoinRequests when switching to it
        if (module == "GroupJoinRequests" && GroupJoinRequestsVM != null)
        {
            LoggingService.Debug("MAIN-VM", "Loading group join requests for the selected group");
            _ = GroupJoinRequestsVM.RefreshCommand.ExecuteAsync(null);
        }

        // Pre-fill group ID in multi-account tabs when navigating to them
        if (module == "MultiAccept" && MultiAcceptVM != null)
            MultiAcceptVM.SetGroupId(GroupId);

        if (module == "AccountManagement" && AccountManagementVM != null)
            AccountManagementVM.LoadAccounts();
    }

    [RelayCommand]
    private async Task LogoutAsync()
    {
        await _loginViewModel.RemoveCurrentAccountFromSavedAsync();
        await _cacheService.DeleteAsync("session");
        _apiService.Logout();
        LogoutRequested?.Invoke();
    }

    [RelayCommand]
    private async Task SwitchToSavedAccountAsync(SavedVrChatAccount? account)
    {
        IsAccountsPopupOpen = false;

        if (account == null)
            return;

        try
        {
            var ok = await _loginViewModel.TrySwitchToSavedAccountFromMainAsync(account);
            if (ok)
            {
                await RefreshAfterAccountSwitchAsync();
            }
            else
            {
                // Switch failed (invalid password or missing cookie). 
                // We must skip the next auto-login so we don't instantly log back into the OLD account.
                _loginViewModel.SkipNextAutoLogin(account.LoginUsername);
                LogoutRequested?.Invoke();
            }
        }
        catch (Exception ex)
        {
            LoggingService.Error("MAIN-VM", ex, $"Account switch to {account.LoginUsername} failed — returning to login screen");
            _loginViewModel.SkipNextAutoLogin(account.LoginUsername);
            LogoutRequested?.Invoke();
        }
    }

    [RelayCommand]
    private async Task AddAccountAsync()
    {
        IsAccountsPopupOpen = false;

        try
        {
            await _loginViewModel.PersistCurrentAccountCacheAsync();
        }
        catch (Exception ex)
        {
            LoggingService.Warn("MAIN-VM", $"Could not persist current account state before switching — session data may be stale. Reason: {ex.Message}");
        }

        _apiService.PrepareForAccountSwitch();
        _loginViewModel.SkipNextAutoLogin();
        LogoutRequested?.Invoke();
    }

    [RelayCommand]
    private async Task ToggleAccountPauseAsync(SavedVrChatAccount? account)
    {
        if (account == null) return;

        account.IsPausedForInviting = !account.IsPausedForInviting;

        var state = account.IsPausedForInviting ? "paused" : "resumed";
        LoggingService.Info("MAIN-VM", $"Inviting {state} for account: {account.DisplayName ?? account.LoginUsername}");

        // Persist the updated registry so the setting survives restarts
        await _loginViewModel.PersistAccountRegistryAsync();
    }

    private async Task RefreshAfterAccountSwitchAsync()
    {
        WelcomeMessage = $"Welcome, {_apiService.CurrentUserDisplayName}!";
        UserProfilePicUrl = _apiService.CurrentUserProfilePicUrl;
        _apiService.CurrentGroupId = GroupId;

        if (GroupInfoVM != null)
            await GroupInfoVM.RefreshCommand.ExecuteAsync(null);
        if (GroupJoinRequestsVM != null)
            await GroupJoinRequestsVM.RefreshCommand.ExecuteAsync(null);

        await _loginViewModel.LoadSavedAccountsAsync();
    }

    private async Task PollApiStatusAsync()
    {
        using var client = new System.Net.Http.HttpClient();
        while (true)
        {
            try
            {
                var response = await client.GetAsync("https://status.vrchat.com/api/v2/status.json");
                if (response.IsSuccessStatusCode)
                {
                    var json = await response.Content.ReadAsStringAsync();
                    var doc = System.Text.Json.JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("status", out var statusNode))
                    {
                        var desc = statusNode.TryGetProperty("description", out var d) ? d.GetString() : "Unknown";
                        var ind = statusNode.TryGetProperty("indicator", out var i) ? i.GetString() : "none";
                        
                        ApiStatusText = desc ?? "Unknown";
                        ApiStatusIndicator = ind ?? "none";
                    }
                }
            }
            catch (Exception ex)
            {
                LoggingService.Warn("MAIN-VM", $"VRChat status check failed — will retry in 30s. Reason: {ex.Message}");
                ApiStatusText = "Status Unavailable";
                ApiStatusIndicator = "unknown";
            }
            
            await Task.Delay(TimeSpan.FromSeconds(30));
        }
    }
}
