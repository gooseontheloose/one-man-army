using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VRCGroupTools.Services;

namespace VRCGroupTools.ViewModels;

public partial class FriendSpamViewModel : ObservableObject
{
    private readonly IVRChatApiService _apiService;
    private readonly ICacheService _cacheService;

    [ObservableProperty] private string _targetUserId = string.Empty;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _statusMessage = "Enter a VRChat user ID and send from all accounts";
    [ObservableProperty] private int _successCount;
    [ObservableProperty] private int _accountCount = 1;

    public ObservableCollection<AccountResultItem> Results { get; } = [];

    public FriendSpamViewModel(IVRChatApiService apiService, ICacheService cacheService)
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

    partial void OnTargetUserIdChanged(string value) => SendAllCommand.NotifyCanExecuteChanged();
    partial void OnIsRunningChanged(bool value) => SendAllCommand.NotifyCanExecuteChanged();

    private bool CanSend() => !IsRunning && !string.IsNullOrWhiteSpace(TargetUserId);

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAllAsync()
    {
        IsRunning = true;
        Results.Clear();
        SuccessCount = 0;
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
            var name = _apiService.CurrentUserDisplayName ?? "primary";

            using var svc = await MultiAccountActionService.CreateAsync(_cacheService, auth, twoFa, name);
            AccountCount = svc.SlotCount;
            StatusMessage = $"Sending friend requests from {svc.SlotCount} account(s)…";

            var progress = new Progress<string>(msg => StatusMessage = msg);
            var results = await svc.SendFriendRequestAllAsync(TargetUserId.Trim(), progress, r =>
            {
                Results.Add(new AccountResultItem { AccountName = r.AccountName, Success = r.Success, StatusMessage = r.StatusMessage });
                SuccessCount = Results.Count(x => x.Success);
            });

            var rateLimitResult = results.FirstOrDefault(r => r.StatusMessage.StartsWith("Rate limited"));
            if (rateLimitResult != null)
            {
                StatusMessage = $"Stopped — {SuccessCount} sent before hitting rate limit. {rateLimitResult.StatusMessage}";
            }
            else
            {
                int skipped = results.Count(r => r.StatusMessage.StartsWith("Skipped"));
                StatusMessage = skipped > 0
                    ? $"Done — {SuccessCount}/{results.Count} sent, {skipped} skipped (Visitor rank)"
                    : $"Done — {SuccessCount}/{results.Count} friend requests sent";
            }

            LoggingService.Info("FriendSpam", $"Friend request to '{TargetUserId}': {SuccessCount}/{results.Count} succeeded");
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
            LoggingService.Error("FriendSpam", ex, "SendAll failed");
        }
        finally
        {
            IsRunning = false;
        }
    }
}
