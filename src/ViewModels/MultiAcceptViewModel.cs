using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VRCGroupTools.Services;

namespace VRCGroupTools.ViewModels;

/// <summary>
/// Accepts all pending group join requests in bulk across every saved account.
/// Useful when multiple accounts co-manage the same group — all process the queue in parallel.
/// Accounts that are not managers of the specified group receive a graceful 403 message.
/// </summary>
public partial class MultiAcceptViewModel : ObservableObject
{
    private readonly IVRChatApiService _apiService;
    private readonly ICacheService _cacheService;

    [ObservableProperty] private string _groupId = string.Empty;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _statusMessage = "Enter a Group ID — all manager accounts will accept pending requests simultaneously";
    [ObservableProperty] private int _totalAccepted;
    [ObservableProperty] private int _accountCount = 1;

    public ObservableCollection<AccountResultItem> Results { get; } = [];

    public MultiAcceptViewModel(IVRChatApiService apiService, ICacheService cacheService)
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

    /// <summary>Pre-fill the group ID from the currently selected group in MainViewModel.</summary>
    public void SetGroupId(string groupId)
    {
        if (!string.IsNullOrWhiteSpace(groupId))
            GroupId = groupId;
    }

    partial void OnGroupIdChanged(string value) => AcceptAllCommand.NotifyCanExecuteChanged();
    partial void OnIsRunningChanged(bool value) => AcceptAllCommand.NotifyCanExecuteChanged();

    private bool CanAccept() => !IsRunning && !string.IsNullOrWhiteSpace(GroupId);

    [RelayCommand(CanExecute = nameof(CanAccept))]
    private async Task AcceptAllAsync()
    {
        IsRunning = true;
        Results.Clear();
        TotalAccepted = 0;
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
            StatusMessage = $"Processing join requests via {svc.SlotCount} account(s)…";

            var progress = new Progress<string>(msg => StatusMessage = msg);
            var results  = await svc.AcceptAllJoinRequestsAsync(GroupId.Trim(), progress);

            foreach (var r in results)
                Results.Add(new AccountResultItem { AccountName = r.AccountName, Success = r.Success, StatusMessage = r.StatusMessage });

            TotalAccepted = results.Sum(r => r.Count);
            var ok = results.Count(r => r.Success);
            StatusMessage = $"Done — {TotalAccepted} request(s) accepted across {ok}/{results.Count} account(s)";
            LoggingService.Info("MultiAccept", $"AcceptAll '{GroupId}': {TotalAccepted} accepted across {ok} accounts");
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
            LoggingService.Error("MultiAccept", ex, "AcceptAll failed");
        }
        finally
        {
            IsRunning = false;
        }
    }
}
