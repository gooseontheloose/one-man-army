using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Newtonsoft.Json.Linq;
using VRCGroupTools.Services;

namespace VRCGroupTools.ViewModels;

public partial class AccountManagementViewModel : ObservableObject
{
    private readonly LoginViewModel _loginVM;
    private readonly ICacheService _cacheService;
    private const string ApiKey = "JlE5Jldo5Jibnk5O5hTx6XVqsJu4WJ26";

    [ObservableProperty] private string _statusMessage = "Loading accounts…";
    [ObservableProperty] private bool _isRefreshingAll;
    [ObservableProperty] private int _accountCount;
    [ObservableProperty] private string _bulkStatusDescription = "";

    private string? _vrChatLaunchExe;

    public ObservableCollection<SavedVrChatAccount> Accounts { get; } = [];

    public AccountManagementViewModel(LoginViewModel loginVM, ICacheService cacheService)
    {
        _loginVM = loginVM;
        _cacheService = cacheService;
        _loginVM.SavedAccounts.CollectionChanged += (_, _) => LoadAccounts();
        LoadAccounts();
    }

    public async void LoadAccounts()
    {
        foreach (var a in Accounts)
            a.PropertyChanged -= OnAccountPropertyChanged;
        Accounts.Clear();

        // Auto-assign profile slots (0-9) to any account that doesn't have one yet
        var usedSlots = new HashSet<int>(_loginVM.SavedAccounts
            .Where(a => a.VrchatProfileSlot.HasValue)
            .Select(a => a.VrchatProfileSlot!.Value));

        bool slotAssigned = false;
        foreach (var a in _loginVM.SavedAccounts)
        {
            if (!a.VrchatProfileSlot.HasValue)
            {
                for (int s = 0; s <= 9; s++)
                {
                    if (usedSlots.Add(s))
                    {
                        a.VrchatProfileSlot = s;
                        slotAssigned = true;
                        break;
                    }
                }
            }
            Accounts.Add(a);
        }

        if (slotAssigned)
        {
            try { await _loginVM.PersistAccountRegistryAsync(); }
            catch (Exception ex) { LoggingService.Warn("ACCOUNT-MGMT", $"Failed to persist profile slots: {ex.Message}"); }
        }

        foreach (var a in Accounts)
            a.PropertyChanged += OnAccountPropertyChanged;

        AccountCount = Accounts.Count;
        StatusMessage = Accounts.Count > 0
            ? $"{Accounts.Count} saved account(s) — click Refresh All to check session status"
            : "No saved accounts found. Log in and save accounts first.";
        LoggingService.Info("ACCOUNT-MGMT", $"Loaded {AccountCount} account(s)");
    }

    private async void OnAccountPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SavedVrChatAccount.EmailLabel)) return;
        try { await _loginVM.PersistAccountRegistryAsync(); }
        catch (Exception ex) { LoggingService.Warn("ACCOUNT-MGMT", $"Failed to save email label: {ex.Message}"); }
    }

    [RelayCommand]
    private async Task RemoveAccountAsync(SavedVrChatAccount? account)
    {
        if (account == null) return;
        await _loginVM.RemoveSavedAccountCommand.ExecuteAsync(account);
    }

    [RelayCommand]
    private void CopyUserId(SavedVrChatAccount? account)
    {
        if (account == null || string.IsNullOrEmpty(account.UserId)) return;
        System.Windows.Clipboard.SetText(account.UserId);
        StatusMessage = "User ID copied to clipboard";
    }

    [RelayCommand]
    private void CopyUsername(SavedVrChatAccount? account)
    {
        if (account == null || string.IsNullOrEmpty(account.LoginUsername)) return;
        System.Windows.Clipboard.SetText(account.LoginUsername);
        StatusMessage = "Username copied to clipboard";
    }

    [RelayCommand]
    private void OpenVrchatProfile(SavedVrChatAccount? account)
    {
        if (account == null || string.IsNullOrEmpty(account.UserId)) return;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            $"https://vrchat.com/home/user/{account.UserId}") { UseShellExecute = true });
    }

    // Called when the user navigates to this page — skips accounts refreshed within the last 5 minutes.
    [RelayCommand]
    private async Task PageActivatedAsync()
    {
        var stale = Accounts
            .Where(a => a.LastRefreshedAtUtc == null ||
                        (DateTime.UtcNow - a.LastRefreshedAtUtc.Value) > TimeSpan.FromMinutes(5))
            .ToList();
        if (stale.Count == 0) return;

        StatusMessage = "Checking session status…";
        await Task.WhenAll(stale.Select(RefreshOneAsync));
        var ok = Accounts.Count(a => a.SessionStatus == AccountSessionStatus.Ok);
        StatusMessage = $"Ready — {ok}/{Accounts.Count} accounts active";
        try { await _loginVM.PersistAccountRegistryAsync(); }
        catch (Exception ex) { LoggingService.Warn("ACCOUNT-MGMT", $"Failed to persist after auto-refresh: {ex.Message}"); }
    }

    [RelayCommand]
    private async Task RefreshAllAsync()
    {
        if (IsRefreshingAll) return;
        IsRefreshingAll = true;
        StatusMessage = "Refreshing all accounts…";
        try
        {
            await Task.WhenAll(Accounts.Select(a => RefreshOneAsync(a)));
            var ok = Accounts.Count(a => a.SessionStatus == AccountSessionStatus.Ok);
            StatusMessage = $"Refresh complete — {ok}/{Accounts.Count} accounts active";
            try { await _loginVM.PersistAccountRegistryAsync(); }
            catch (Exception ex) { LoggingService.Warn("ACCOUNT-MGMT", $"Failed to persist after refresh: {ex.Message}"); }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Refresh error: {ex.Message}";
            LoggingService.Error("ACCOUNT-MGMT", ex, "RefreshAll failed");
        }
        finally
        {
            IsRefreshingAll = false;
        }
    }

    [RelayCommand]
    private async Task RefreshOneAsync(SavedVrChatAccount? account)
    {
        if (account == null) return;
        try
        {
            var sessionKey = VrChatAccountStorageKeys.SessionFor(account.UserId);
            var session = await _cacheService.LoadAsync<CachedSession>(sessionKey);
            if (session == null || string.IsNullOrEmpty(session.AuthCookie))
            {
                account.SessionStatus = AccountSessionStatus.NeedsManualAuth;
                account.TrustRank = "Unknown";
                account.LastRefreshedAtUtc = DateTime.UtcNow;
                return;
            }

            account.AuthToken = session.AuthCookie;

            using var client = new HttpClient { BaseAddress = new Uri("https://api.vrchat.cloud/api/1/") };
            client.DefaultRequestHeaders.Add("User-Agent", "VRCGroupTools/1.0");
            var cookie = $"auth={session.AuthCookie}" +
                (string.IsNullOrEmpty(session.TwoFactorAuth) ? "" : $"; twoFactorAuth={session.TwoFactorAuth}");
            client.DefaultRequestHeaders.Add("Cookie", cookie);

            var resp = await client.GetAsync($"auth/user?apiKey={ApiKey}");
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                account.SessionStatus = AccountSessionStatus.NeedsReLogin;
                account.TrustRank = "Unknown";
                account.LastRefreshedAtUtc = DateTime.UtcNow;
                return;
            }
            if (!resp.IsSuccessStatusCode)
            {
                account.SessionStatus = AccountSessionStatus.NeedsManualAuth;
                account.TrustRank = "Unknown";
                account.LastRefreshedAtUtc = DateTime.UtcNow;
                return;
            }

            var json = await resp.Content.ReadAsStringAsync();
            var obj = JObject.Parse(json);
            if (obj["requiresTwoFactorAuth"]?.ToObject<bool>() == true)
            {
                account.SessionStatus = AccountSessionStatus.NeedsManualAuth;
                account.TrustRank = "Unknown";
                account.LastRefreshedAtUtc = DateTime.UtcNow;
                return;
            }

            account.SessionStatus = AccountSessionStatus.Ok;
            var tags = obj["tags"]?.ToObject<List<string>>() ?? [];
            account.TrustRank = ParseTrustRank(tags);
            account.CurrentStatus = obj["status"]?.ToString() ?? "offline";
            account.StatusDescription = obj["statusDescription"]?.ToString() ?? "";
            account.LastRefreshedAtUtc = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            LoggingService.Warn("ACCOUNT-MGMT", $"Refresh failed for {account.LoginUsername}: {ex.Message}");
            account.SessionStatus = AccountSessionStatus.NeedsManualAuth;
            // Don't update LastRefreshedAtUtc on network errors so it retries next visit
        }
    }

    [RelayCommand]
    private async Task BulkSetStatusAsync(string? status)
    {
        if (string.IsNullOrEmpty(status) || Accounts.Count == 0) return;
        StatusMessage = $"Setting status '{status}' for all accounts…";
        var results = await Task.WhenAll(Accounts.ToList().Select(a => SetStatusForAccountAsync(a, status, BulkStatusDescription)));
        var ok = results.Count(r => r);
        StatusMessage = $"Status '{status}' applied — {ok}/{Accounts.Count} accounts updated";
        try { await _loginVM.PersistAccountRegistryAsync(); }
        catch (Exception ex) { LoggingService.Warn("ACCOUNT-MGMT", $"Failed to persist after bulk status: {ex.Message}"); }
    }

    private async Task<bool> SetStatusForAccountAsync(SavedVrChatAccount account, string status, string description)
    {
        try
        {
            var sessionKey = VrChatAccountStorageKeys.SessionFor(account.UserId);
            var session = await _cacheService.LoadAsync<CachedSession>(sessionKey);
            if (session == null || string.IsNullOrEmpty(session.AuthCookie)) return false;

            using var client = new HttpClient { BaseAddress = new Uri("https://api.vrchat.cloud/api/1/") };
            client.DefaultRequestHeaders.Add("User-Agent", "VRCGroupTools/1.0");
            var cookie = $"auth={session.AuthCookie}" +
                (string.IsNullOrEmpty(session.TwoFactorAuth) ? "" : $"; twoFactorAuth={session.TwoFactorAuth}");
            client.DefaultRequestHeaders.Add("Cookie", cookie);

            var body = System.Text.Json.JsonSerializer.Serialize(new { status, statusDescription = description });
            var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            var resp = await client.PutAsync($"users/{account.UserId}?apiKey={ApiKey}", content);

            if (resp.IsSuccessStatusCode)
            {
                account.CurrentStatus = status;
                account.StatusDescription = description;
                return true;
            }
            LoggingService.Warn("ACCOUNT-MGMT", $"SetStatus returned {(int)resp.StatusCode} for {account.LoginUsername}");
            return false;
        }
        catch (Exception ex)
        {
            LoggingService.Warn("ACCOUNT-MGMT", $"SetStatus failed for {account.LoginUsername}: {ex.Message}");
            return false;
        }
    }

    [RelayCommand]
    private void CopyAuthToken(SavedVrChatAccount? account)
    {
        if (account == null || string.IsNullOrEmpty(account.AuthToken)) return;
        System.Windows.Clipboard.SetText(account.AuthToken);
        StatusMessage = "Auth token copied to clipboard";
    }

    [RelayCommand]
    private void ToggleAuthTokenVisibility(SavedVrChatAccount? account)
    {
        if (account == null) return;
        account.ShowAuthToken = !account.ShowAuthToken;
    }

    [RelayCommand]
    private Task SetStatusJoinMeAsync(SavedVrChatAccount? account) => SetAccountStatusAsync(account, "join me");

    [RelayCommand]
    private Task SetStatusActiveAsync(SavedVrChatAccount? account) => SetAccountStatusAsync(account, "active");

    [RelayCommand]
    private Task SetStatusAskMeAsync(SavedVrChatAccount? account) => SetAccountStatusAsync(account, "ask me");

    [RelayCommand]
    private Task SetStatusBusyAsync(SavedVrChatAccount? account) => SetAccountStatusAsync(account, "busy");

    private async Task SetAccountStatusAsync(SavedVrChatAccount? account, string status)
    {
        if (account == null) return;
        var name = account.DisplayName ?? account.LoginUsername;
        StatusMessage = $"Setting '{status}' for {name}…";
        var ok = await SetStatusForAccountAsync(account, status, account.StatusDescription);
        StatusMessage = ok ? $"Status '{status}' set for {name}" : $"Failed to set status for {name}";
        if (ok)
        {
            try { await _loginVM.PersistAccountRegistryAsync(); }
            catch (Exception ex) { LoggingService.Warn("ACCOUNT-MGMT", $"Failed to persist after individual status: {ex.Message}"); }
        }
    }

    [RelayCommand]
    private void LaunchVRChat(SavedVrChatAccount? account)
    {
        if (account == null) return;

        _vrChatLaunchExe ??= FindVrChatLaunchExe();
        if (_vrChatLaunchExe == null)
        {
            StatusMessage = "launch.exe not found — is VRChat installed via Steam?";
            return;
        }

        if (!account.VrchatProfileSlot.HasValue)
        {
            StatusMessage = "No profile slot assigned — navigate away and back to trigger assignment";
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_vrChatLaunchExe)
            {
                Arguments = $"--profile={account.VrchatProfileSlot} --no-vr",
                UseShellExecute = true
            });
            StatusMessage = $"Launched VRChat for {account.DisplayName ?? account.LoginUsername} (profile {account.VrchatProfileSlot})";
            LoggingService.Info("ACCOUNT-MGMT", $"VRChat launched — profile={account.VrchatProfileSlot} account={account.LoginUsername}");
        }
        catch (Exception ex)
        {
            StatusMessage = $"Launch failed: {ex.Message}";
            LoggingService.Error("ACCOUNT-MGMT", ex, "LaunchVRChat failed");
        }
    }

    private static string? FindVrChatLaunchExe()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam")
                         ?? Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Valve\Steam")
                         ?? Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("InstallPath") is string steamPath)
            {
                var path = Path.Combine(steamPath, "steamapps", "common", "VRChat", "launch.exe");
                if (File.Exists(path)) return path;
            }
        }
        catch { }

        string[] fallbacks =
        [
            @"C:\Program Files (x86)\Steam\steamapps\common\VRChat\launch.exe",
            @"C:\Program Files\Steam\steamapps\common\VRChat\launch.exe",
        ];
        return fallbacks.FirstOrDefault(File.Exists);
    }

    private static string ParseTrustRank(List<string> tags)
    {
        if (tags.Contains("system_trust_legend") || tags.Contains("system_trust_veteran")) return "Trusted User";
        if (tags.Contains("system_trust_trusted")) return "Known User";
        if (tags.Contains("system_trust_known")) return "User";
        if (tags.Contains("system_trust_basic")) return "New User";
        if (tags.Any(t => t.StartsWith("system_trust"))) return "New User";
        return "Visitor";
    }
}
