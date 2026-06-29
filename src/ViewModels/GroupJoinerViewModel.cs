using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VRCGroupTools.Services;

namespace VRCGroupTools.ViewModels;

/// <summary>UI result row shared by GroupJoiner, MultiAccept, and ReportHub views.</summary>
public class AccountResultItem
{
    public string AccountName { get; set; } = string.Empty;
    public bool Success { get; set; }
    public string StatusMessage { get; set; } = string.Empty;
    public string StatusColor => Success ? "#4CAF50" : "#F44336";
    public string Icon => Success ? "✅" : "❌";
}

/// <summary>
/// Joins a specified VRChat group on every saved account simultaneously.
/// Uses the same per-account HttpClient pool as burst inviting.
/// </summary>
public partial class GroupJoinerViewModel : ObservableObject
{
    private readonly IVRChatApiService _apiService;
    private readonly ICacheService _cacheService;

    [ObservableProperty] private string _groupId = string.Empty;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _statusMessage = "Enter a Group ID — all saved accounts will join simultaneously";
    [ObservableProperty] private int _accountCount = 1;

    public ObservableCollection<AccountResultItem> Results { get; } = [];

    public GroupJoinerViewModel(IVRChatApiService apiService, ICacheService cacheService)
    {
        _apiService = apiService;
        _cacheService = cacheService;
        _ = LoadAccountCountAsync();
    }

    private async Task LoadAccountCountAsync()
    {
        try
        {
            var registry = await _cacheService.LoadAsync<VrChatAccountRegistry>(VrChatAccountRegistry.CacheKey);
            AccountCount = (registry?.Accounts?.Count ?? 0) + 1;
        }
        catch { AccountCount = 1; }
    }

    partial void OnGroupIdChanged(string value) => JoinAllCommand.NotifyCanExecuteChanged();
    partial void OnIsRunningChanged(bool value) => JoinAllCommand.NotifyCanExecuteChanged();

    private bool CanJoin() => !IsRunning && !string.IsNullOrWhiteSpace(GroupId);

    [RelayCommand(CanExecute = nameof(CanJoin))]
    private async Task JoinAllAsync()
    {
        IsRunning = true;
        Results.Clear();
        StatusMessage = "Building account pool…";

        try
        {
            var auth = _apiService.GetAuthCookie();
            if (string.IsNullOrEmpty(auth))
            {
                StatusMessage = "Not logged in — cannot build account pool";
                return;
            }

            var twoFa = _apiService.GetTwoFactorCookie();
            var name  = _apiService.CurrentUserDisplayName ?? "primary";

            using var svc = await MultiAccountActionService.CreateAsync(_cacheService, auth, twoFa, name);
            AccountCount = svc.SlotCount;
            StatusMessage = $"Joining on {svc.SlotCount} account(s)…";

            var progress = new Progress<string>(msg => StatusMessage = msg);
            var results  = await svc.JoinGroupAllAsync(GroupId.Trim(), progress);

            foreach (var r in results)
                Results.Add(new AccountResultItem { AccountName = r.AccountName, Success = r.Success, StatusMessage = r.StatusMessage });

            var ok = results.Count(r => r.Success);
            StatusMessage = $"Done — {ok}/{results.Count} accounts joined {GroupId.Trim()} successfully";
            LoggingService.Info("GroupJoiner", $"Join '{GroupId}': {ok}/{results.Count} succeeded");
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
            LoggingService.Error("GroupJoiner", ex, "JoinAll failed");
        }
        finally
        {
            IsRunning = false;
        }
    }
}
