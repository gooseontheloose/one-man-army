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

        AccountCount = Accounts.Count;
        StatusMessage = Accounts.Count > 0
            ? $"{Accounts.Count} saved account(s) — click Refresh All to check session status"
            : "No saved accounts found. Log in and save accounts first.";
        LoggingService.Info("ACCOUNT-MGMT", $"Loaded {AccountCount} account(s)");
    }

    [RelayCommand]
    private async Task RefreshAllAsync()
    {
        if (IsRefreshingAll) return;
        IsRefreshingAll = true;
        StatusMessage = "Refreshing all accounts…";
        try
        {
            var tasks = Accounts.Select(a => RefreshOneAsync(a)).ToList();
            await Task.WhenAll(tasks);
            var ok = Accounts.Count(a => a.SessionStatus == AccountSessionStatus.Ok);
            StatusMessage = $"Refresh complete — {ok}/{Accounts.Count} accounts active";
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
                return;
            }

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
                return;
            }
            if (!resp.IsSuccessStatusCode)
            {
                account.SessionStatus = AccountSessionStatus.NeedsManualAuth;
                account.TrustRank = "Unknown";
                return;
            }

            var json = await resp.Content.ReadAsStringAsync();
            var obj = JObject.Parse(json);
            if (obj["requiresTwoFactorAuth"]?.ToObject<bool>() == true)
            {
                account.SessionStatus = AccountSessionStatus.NeedsManualAuth;
                account.TrustRank = "Unknown";
                return;
            }

            account.SessionStatus = AccountSessionStatus.Ok;
            var tags = obj["tags"]?.ToObject<List<string>>() ?? [];
            account.TrustRank = ParseTrustRank(tags);
        }
        catch (Exception ex)
        {
            LoggingService.Warn("ACCOUNT-MGMT", $"Refresh failed for {account.LoginUsername}: {ex.Message}");
            account.SessionStatus = AccountSessionStatus.NeedsManualAuth;
            account.TrustRank = "Unknown";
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
