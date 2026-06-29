using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VRCGroupTools.Services;

namespace VRCGroupTools.ViewModels;

public class SavedAvatarEntry
{
    public string AvatarId { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public DateTime SavedAt { get; set; } = DateTime.UtcNow;
}

public partial class AvatarSyncViewModel : ObservableObject
{
    private readonly IVRChatApiService _apiService;
    private readonly ICacheService _cacheService;
    private const string FavoritesKey = "AvatarSync_Favorites";

    [ObservableProperty] private string _avatarId = string.Empty;
    [ObservableProperty] private string _avatarLabel = string.Empty;
    [ObservableProperty] private SavedAvatarEntry? _selectedFavorite;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _statusMessage = "Enter an avatar ID or select a favorite, then sync all accounts";
    [ObservableProperty] private int _successCount;
    [ObservableProperty] private int _accountCount = 1;

    public ObservableCollection<SavedAvatarEntry> Favorites { get; } = [];
    public ObservableCollection<AccountResultItem> Results { get; } = [];

    public AvatarSyncViewModel(IVRChatApiService apiService, ICacheService cacheService)
    {
        _apiService = apiService;
        _cacheService = cacheService;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            var registry = await _cacheService.LoadAsync<VrChatAccountRegistry>(VrChatAccountRegistry.CacheKey);
            AccountCount = (registry?.Accounts?.Count ?? 0) + 1;
        }
        catch { AccountCount = 1; }

        try
        {
            var saved = await _cacheService.LoadAsync<List<SavedAvatarEntry>>(FavoritesKey);
            if (saved != null)
                foreach (var e in saved)
                    Favorites.Add(e);
        }
        catch { }
    }

    partial void OnAvatarIdChanged(string value) { SyncAllCommand.NotifyCanExecuteChanged(); SaveFavoriteCommand.NotifyCanExecuteChanged(); }
    partial void OnIsRunningChanged(bool value) { SyncAllCommand.NotifyCanExecuteChanged(); SaveFavoriteCommand.NotifyCanExecuteChanged(); }
    partial void OnSelectedFavoriteChanged(SavedAvatarEntry? value)
    {
        if (value != null)
            AvatarId = value.AvatarId;
    }

    private bool CanSync() => !IsRunning && !string.IsNullOrWhiteSpace(AvatarId);
    private bool CanSave() => !IsRunning && !string.IsNullOrWhiteSpace(AvatarId);

    [RelayCommand]
    private void SelectFavorite(SavedAvatarEntry? entry)
    {
        if (entry != null)
            SelectedFavorite = entry;
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveFavoriteAsync()
    {
        var id = AvatarId.Trim();
        var label = string.IsNullOrWhiteSpace(AvatarLabel) ? id : AvatarLabel.Trim();

        if (Favorites.Any(f => f.AvatarId == id)) return;

        var entry = new SavedAvatarEntry { AvatarId = id, Label = label, SavedAt = DateTime.UtcNow };
        Favorites.Add(entry);
        AvatarLabel = string.Empty;
        await _cacheService.SaveAsync(FavoritesKey, Favorites.ToList());
        LoggingService.Info("AvatarSync", $"Saved avatar favorite: {label} ({id})");
    }

    [RelayCommand]
    private async Task RemoveFavoriteAsync(SavedAvatarEntry? entry)
    {
        if (entry == null) return;
        Favorites.Remove(entry);
        if (SelectedFavorite == entry) SelectedFavorite = null;
        await _cacheService.SaveAsync(FavoritesKey, Favorites.ToList());
    }

    [RelayCommand(CanExecute = nameof(CanSync))]
    private async Task SyncAllAsync()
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
            var targetId = AvatarId.Trim();

            using var svc = await MultiAccountActionService.CreateAsync(_cacheService, auth, twoFa, name);
            AccountCount = svc.SlotCount;
            StatusMessage = $"Syncing avatar on {svc.SlotCount} account(s)…";

            var progress = new Progress<string>(msg => StatusMessage = msg);
            var results = await svc.ChangeAvatarAllAsync(targetId, progress);

            foreach (var r in results)
                Results.Add(new AccountResultItem { AccountName = r.AccountName, Success = r.Success, StatusMessage = r.StatusMessage });

            SuccessCount = results.Count(r => r.Success);
            StatusMessage = $"Done — {SuccessCount}/{results.Count} accounts switched to avatar";
            LoggingService.Info("AvatarSync", $"Avatar sync '{targetId}': {SuccessCount}/{results.Count} succeeded");
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
            LoggingService.Error("AvatarSync", ex, "SyncAll failed");
        }
        finally
        {
            IsRunning = false;
        }
    }
}
