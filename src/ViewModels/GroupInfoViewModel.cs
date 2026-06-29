using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using VRCGroupTools.Data;
using VRCGroupTools.Data.Models;
using VRCGroupTools.Services;

namespace VRCGroupTools.ViewModels;

public partial class GroupInfoViewModel : ObservableObject
{
    private readonly IVRChatApiService _apiService;
    private readonly MainViewModel _mainViewModel;
    private readonly ICacheService _cacheService;
    private readonly IDatabaseService _databaseService;
    private readonly IInviteSessionTracker _inviteSessionTracker;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _groupId = string.Empty;
    [ObservableProperty] private int _memberCount;
    [ObservableProperty] private int _onlineCount;
    [ObservableProperty] private int _invitedMemberCount;
    [ObservableProperty] private int _currentSessionInvitedCount;
    [ObservableProperty] private string _createdAt = string.Empty;
    [ObservableProperty] private string _joinedAt = string.Empty;
    [ObservableProperty] private string _groupUrl = string.Empty;
    [ObservableProperty] private string _description = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private string _iconUrl = string.Empty;
    [ObservableProperty] private string _bannerUrl = string.Empty;

    [ObservableProperty] private bool _isProgressVisible;
    [ObservableProperty] private int _progressValue;
    [ObservableProperty] private int _progressMax;
    [ObservableProperty] private string _progressText = string.Empty;

    public GroupInfoViewModel()
    {
        _apiService = App.Services.GetRequiredService<IVRChatApiService>();
        _mainViewModel = App.Services.GetRequiredService<MainViewModel>();
        _cacheService = App.Services.GetRequiredService<ICacheService>();
        _databaseService = App.Services.GetRequiredService<IDatabaseService>();
        _inviteSessionTracker = App.Services.GetRequiredService<IInviteSessionTracker>();
        _inviteSessionTracker.CurrentSessionCountChanged += OnCurrentSessionCountChanged;
    }

    /// <summary>
    /// Atomically applies all group data properties on the UI thread.
    /// </summary>
    public void ApplyGroupData(
        string name,
        string groupId,
        int memberCount,
        int onlineCount,
        string createdAt,
        string joinedAt,
        string groupUrl,
        string description,
        string iconUrl,
        string bannerUrl)
    {
        Name = name;
        GroupId = groupId;
        MemberCount = memberCount;
        OnlineCount = onlineCount;
        CreatedAt = createdAt;
        JoinedAt = joinedAt;
        GroupUrl = groupUrl;
        Description = description;
        IconUrl = iconUrl;
        BannerUrl = bannerUrl;
        ErrorMessage = string.Empty;

        LoggingService.Info("GroupInfo", $"ApplyGroupData: Name='{name}', Members={memberCount}, Online={onlineCount}, Url='{groupUrl}'");
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        var groupId = _mainViewModel.GroupId;
        if (string.IsNullOrWhiteSpace(groupId))
        {
            ErrorMessage = "Set a Group ID first.";
            return;
        }

        IsBusy = true;
        ErrorMessage = string.Empty;

        try
        {
            LoggingService.Debug("GroupInfo", $"Fetching group info for {groupId}");

            var info = await _apiService.GetGroupAsync(groupId);
            if (info == null)
            {
                ErrorMessage = "Failed to load group info (null response).";
                return;
            }

            var createdAt = info.CreatedAt?.ToLocalTime().ToString("g") ?? "Unknown";
            var groupUrl = $"https://vrchat.com/home/group/{info.Id}";

            var joinedAt = "Not in group";
            if (!string.IsNullOrWhiteSpace(_apiService.CurrentUserId))
            {
                var memberInfo = await _apiService.GetGroupMemberAsync(groupId, _apiService.CurrentUserId);
                if (memberInfo != null)
                {
                    joinedAt = string.IsNullOrWhiteSpace(memberInfo.JoinedAt)
                        ? "Member"
                        : memberInfo.JoinedAt;
                }
            }

            // Apply all data atomically on UI thread
            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                ApplyGroupData(
                    name: info.Name ?? string.Empty,
                    groupId: info.Id ?? string.Empty,
                    memberCount: info.MemberCount,
                    onlineCount: info.OnlineCount,
                    createdAt: createdAt,
                    joinedAt: joinedAt,
                    groupUrl: groupUrl,
                    description: info.Description ?? string.Empty,
                    iconUrl: info.IconUrl ?? string.Empty,
                    bannerUrl: info.BannerUrl ?? string.Empty);
            });

            await RefreshInviteStatsAsync(groupId);

            await _cacheService.SaveAsync($"group_info_{groupId}", new GroupInfoCache
            {
                Name = info.Name ?? string.Empty,
                GroupId = info.Id ?? string.Empty,
                MemberCount = info.MemberCount,
                OnlineCount = info.OnlineCount,
                CreatedAt = createdAt,
                JoinedAt = joinedAt,
                GroupUrl = groupUrl,
                Description = info.Description ?? string.Empty,
                IconUrl = info.IconUrl ?? string.Empty,
                BannerUrl = info.BannerUrl ?? string.Empty
            });

            LoggingService.Info("GroupInfo", "Refresh complete");
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Error: {ex.Message}";
            LoggingService.Error("GroupInfo", ex, "RefreshAsync failed");
        }
        finally
        {
            IsBusy = false;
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
                // Always add the main account client explicitly since it's already added in the API service
                // But the API service defaults to just itself if burstClients is null.
                // However, if we pass burstClients, the API service iterates ONLY over burstClients.
                // To keep the main account, we should probably just rely on the API service if no extra accounts exist, 
                // but if we create burstClients, we should include the main account?
                // Wait, if we just create clients for the EXTRA accounts, and add them, we also need a client for the main account.
                // Or better yet, we can let VRChatApiService just use the passed clients.
                // Actually, VRChatApiService uses `(burstClients != null && burstClients.Count > 0) ? burstClients : ...`
                // So if we include all cached sessions (including the main one), it will work perfectly.
                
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
            LoggingService.Error("GroupInfo", ex, "Failed to load burst clients");
        }
        return burstClients;
    }

    [RelayCommand]
    private async Task LoadGroupMembersToDbAsync()
    {
        if (IsBusy)
            return;

        var groupId = _mainViewModel.GroupId;
        if (string.IsNullOrWhiteSpace(groupId))
        {
            ErrorMessage = "Set a Group ID first.";
            return;
        }

        IsBusy = true;
        ErrorMessage = string.Empty;
        IsProgressVisible = true;
        ProgressValue = 0;
        ProgressMax = 0;
        ProgressText = "Fetching group members...";

        try
        {
            var burstClients = await GetBurstClientsAsync();
            var members = await _apiService.GetGroupMembersAsync(groupId, null, burstClients);
            
            foreach (var client in burstClients) client.Dispose();
            var memberRecords = members
                .Where(m => !string.IsNullOrWhiteSpace(m.UserId))
                .Select(m => new InviteAttemptRecord
                {
                    UserId = m.UserId,
                    DisplayName = m.DisplayName,
                    Success = false,
                    ErrorMessage = "Skipped: user already in group"
                })
                .ToList();

            // Count how many are genuinely new before writing
            var existingIds = await _databaseService.GetInviteAttemptedUserIdsAsync(groupId);
            var newCount = memberRecords.Count(r => !existingIds.Contains(r.UserId));
            var total = memberRecords.Count;

            ProgressMax = total;
            ProgressValue = 0;
            ProgressText = $"Writing {total} members to DB ({newCount} new)...";

            await _databaseService.SaveInviteAttemptsAsync(groupId, memberRecords, (done, tot) =>
            {
                _ = Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    ProgressMax = tot;
                    ProgressValue = done;
                    ProgressText = $"Writing members to DB... ({done}/{tot})";
                });
            });

            ProgressText = $"Done. {newCount} new / {total} total members added.";

            await RefreshInviteStatsAsync(groupId);

            MessageBox.Show(
                $"{newCount} new members added out of {total} fetched (rest were already in DB).",
                "Invite DB Updated",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to load members into invite DB: {ex.Message}";
            LoggingService.Error("GroupInfo", ex, "LoadGroupMembersToDbAsync failed");
        }
        finally
        {
            IsBusy = false;
            IsProgressVisible = false;
        }
    }

    [RelayCommand]
    private async Task LoadPendingInvitesToDbAsync()
    {
        if (IsBusy)
            return;

        var groupId = _mainViewModel.GroupId;
        if (string.IsNullOrWhiteSpace(groupId))
        {
            ErrorMessage = "Set a Group ID first.";
            return;
        }

        IsBusy = true;
        ErrorMessage = string.Empty;
        IsProgressVisible = true;
        ProgressValue = 0;
        ProgressMax = 0;
        ProgressText = "Fetching pending group invites...";

        try
        {
            var burstClients = await GetBurstClientsAsync();
            var invites = await _apiService.GetGroupInvitesSentAsync(groupId, null, burstClients);

            foreach (var client in burstClients) client.Dispose();
            var inviteRecords = invites
                .Where(i => i != null && !string.IsNullOrWhiteSpace(i.UserId))
                .Select(i => new InviteAttemptRecord
                {
                    UserId = i.UserId,
                    DisplayName = string.IsNullOrWhiteSpace(i.DisplayName) ? null : i.DisplayName,
                    Success = true,
                    ErrorMessage = null
                })
                .ToList();

            // Count how many are genuinely new before writing
            var existingIds = await _databaseService.GetInviteAttemptedUserIdsAsync(groupId);
            var newCount = inviteRecords.Count(r => !existingIds.Contains(r.UserId));
            var total = inviteRecords.Count;

            ProgressMax = total;
            ProgressValue = 0;
            ProgressText = $"Writing {total} pending invites to DB ({newCount} new)...";

            await _databaseService.SaveInviteAttemptsAsync(groupId, inviteRecords, (done, tot) =>
            {
                _ = Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    ProgressValue = done;
                    ProgressText = $"Writing invites to DB... ({done}/{tot})";
                });
            });

            ProgressText = $"Done. {newCount} new / {total} total invites added.";

            await RefreshInviteStatsAsync(groupId);

            MessageBox.Show(
                $"{newCount} new invites added out of {total} fetched (rest were already in DB).",
                "Invite DB Updated",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to load invites into invite DB: {ex.Message}";
            LoggingService.Error("GroupInfo", ex, "LoadPendingInvitesToDbAsync failed");
        }
        finally
        {
            IsBusy = false;
            IsProgressVisible = false;
        }
    }

    private async Task RefreshInviteStatsAsync(string groupId)
    {
        if (string.IsNullOrWhiteSpace(groupId))
            return;

        try
        {
            InvitedMemberCount = await _databaseService.GetTotalInvitedMembersAsync(groupId);
            CurrentSessionInvitedCount = _inviteSessionTracker.GetCurrentSessionCount(groupId);
        }
        catch (Exception ex)
        {
            LoggingService.Warn("GroupInfo", $"Failed to refresh invite stats: {ex.Message}");
        }
    }

    private void OnCurrentSessionCountChanged(string groupId)
    {
        if (!string.Equals(_mainViewModel.GroupId, groupId, StringComparison.OrdinalIgnoreCase))
            return;

        Application.Current.Dispatcher.InvokeAsync(async () =>
        {
            await RefreshInviteStatsAsync(groupId);
        });
    }

    private class GroupInfoCache
    {
        public string Name { get; set; } = string.Empty;
        public string GroupId { get; set; } = string.Empty;
        public int MemberCount { get; set; }
        public int OnlineCount { get; set; }
        public string CreatedAt { get; set; } = string.Empty;
        public string JoinedAt { get; set; } = string.Empty;
        public string GroupUrl { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string IconUrl { get; set; } = string.Empty;
        public string BannerUrl { get; set; } = string.Empty;
    }
}
