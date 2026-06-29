using System.Collections.ObjectModel;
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

    public ObservableCollection<SavedVrChatAccount> Accounts { get; } = [];

    public AccountManagementViewModel(LoginViewModel loginVM, ICacheService cacheService)
    {
        _loginVM = loginVM;
        _cacheService = cacheService;
        _loginVM.SavedAccounts.CollectionChanged += (_, _) => LoadAccounts();
    }

    public void LoadAccounts()
    {
        Accounts.Clear();
        foreach (var a in _loginVM.SavedAccounts)
            Accounts.Add(a);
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
