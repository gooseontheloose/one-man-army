using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VRCGroupTools.Services;

namespace VRCGroupTools.ViewModels;

public partial class LoginViewModel : ObservableObject
{
    private readonly IVRChatApiService _apiService;
    private readonly ICacheService _cacheService;

    [ObservableProperty]
    private string _username = "";

    [ObservableProperty]
    private string _password = "";

    [ObservableProperty]
    private string _twoFactorCode = "";

    [ObservableProperty]
    private string _statusMessage = "";

    [ObservableProperty]
    private string _statusColor = "White";

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _showTwoFactor;

    [ObservableProperty]
    private bool _rememberMe = true;

    [ObservableProperty]
    private bool _isAutoLoggingIn;

    [ObservableProperty]
    private bool _showPassword;

    [ObservableProperty]
    private string _selectedAuthType = "totp";

    [ObservableProperty]
    private List<string> _availableAuthTypes = ["totp"];

    [ObservableProperty]
    private ObservableCollection<SavedVrChatAccount> _savedAccounts = [];

    /// <summary>When true, the next <see cref="TryAutoLoginAsync"/> will not restore disk session (used for "Add account").</summary>
    private bool _skipAutoLoginOnce;

    public event Action? LoginSuccessful;

    public LoginViewModel(IVRChatApiService apiService, ICacheService cacheService)
    {
        _apiService = apiService;
        _cacheService = cacheService;
        LoggingService.Debug("AUTH", "LoginViewModel initialized");
    }

    public async Task LoadSavedAccountsAsync()
    {
        await MigrateLegacySingleAccountCacheAsync();
        var reg = await GetRegistryAsync();

        // Preserve any runtime SessionStatus values that were set by the background validator
        var existingStatuses = SavedAccounts.ToDictionary(a => a.UserId, a => a.SessionStatus);

        var newList = reg.Accounts.OrderByDescending(a => a.LastUsedAtUtc).ToList();
        foreach (var account in newList)
        {
            if (existingStatuses.TryGetValue(account.UserId, out var status))
                account.SessionStatus = status;
        }

        SavedAccounts = new ObservableCollection<SavedVrChatAccount>(newList);
    }

    private string? _preserveUsernameOnSkip;

    /// <summary>Call before opening the login window to prevent restoring the last session.</summary>
    public void SkipNextAutoLogin(string? preserveUsername = null)
    {
        _skipAutoLoginOnce = true;
        _preserveUsernameOnSkip = preserveUsername;
    }

    public async Task TryAutoLoginAsync()
    {
        try
        {
            LoggingService.Debug("AUTH", "Checking for cached sessions to attempt automatic login");
            await MigrateLegacySingleAccountCacheAsync();

            if (_skipAutoLoginOnce)
            {
                _skipAutoLoginOnce = false;
                LoggingService.Debug("AUTH", "Auto-login skipped — showing login form (add-account or explicit skip)");
                Username = _preserveUsernameOnSkip ?? "";
                _preserveUsernameOnSkip = null;
                Password = "";
                ShowTwoFactor = false;
                TwoFactorCode = "";
                SetStatus("", "White");
                return;
            }

            IsAutoLoggingIn = true;
            var reg = await GetRegistryAsync();

            if (!string.IsNullOrWhiteSpace(reg.LastActiveUserId))
            {
                var entry = reg.Accounts.FirstOrDefault(a => a.UserId == reg.LastActiveUserId);
                var sessionKey = string.IsNullOrWhiteSpace(reg.LastActiveUserId)
                    ? null
                    : VrChatAccountStorageKeys.SessionFor(reg.LastActiveUserId);
                CachedSession? cachedSession = null;
                if (!string.IsNullOrEmpty(sessionKey))
                    cachedSession = await _cacheService.LoadAsync<CachedSession>(sessionKey);

                if (cachedSession != null && !string.IsNullOrEmpty(cachedSession.AuthCookie))
                {
                    LoggingService.Info("AUTH", "Found last active session — attempting to restore without requiring login");
                    SetStatus("Restoring session...", "Orange");

                    // Load stored credentials so RestoreSessionAsync can silently re-login on IP change
                    if (!string.IsNullOrEmpty(entry?.UserId))
                        await TryLoadRememberedPasswordForAsync(entry.UserId);

                    var result = await _apiService.RestoreSessionAsync(
                        cachedSession.AuthCookie, cachedSession.TwoFactorAuth,
                        username: Username, password: Password);

                    if (result.Success)
                    {
                        LoggingService.Success("AUTH", "Session restored successfully — user is logged in");
                        SetStatus($"Welcome back, {result.DisplayName}!", "Green");
                        // Persist fresh cookies in case the session was silently renewed
                        await SaveCredentialsAndSessionAsync();
                        await TouchAccountAsync(reg.LastActiveUserId!, Username);
                        await Task.Delay(800);
                        LoginSuccessful?.Invoke();
                        return;
                    }

                    LoggingService.Warn("AUTH", $"Session restore failed — may need to re-login. Reason: {result.Message}");
                    if (!string.IsNullOrEmpty(sessionKey))
                        await _cacheService.DeleteAsync(sessionKey);
                }

                if (entry != null)
                {
                    Username = entry.LoginUsername;
                    await TryLoadRememberedPasswordForAsync(entry.UserId);

                    if (!string.IsNullOrEmpty(Username) && !string.IsNullOrEmpty(Password))
                    {
                        LoggingService.Info("AUTH", "Cached session is invalid — attempting silent re-login with stored credentials");
                        await LoginAsync();
                        // If LoginAsync succeeds, it will invoke LoginSuccessful and IsLoggedIn will be true
                        if (_apiService.IsLoggedIn) return;
                    }
                }
            }

            // ── If we're still here (login failed), clear status ────────────────────────────
            SetStatus("", "White");
        }
        catch (Exception ex)
        {
            LoggingService.Error("AUTH", ex, "Unexpected error during auto-login");
        }
        finally
        {
            IsAutoLoggingIn = false;
            if (!_apiService.IsLoggedIn)
                SetStatus("", "White");

            await LoadSavedAccountsAsync();

            // Kick off background session health-check for all saved accounts.
            // Must run AFTER LoadSavedAccountsAsync so SavedAccounts is populated.
            // Runs regardless of which login path succeeded (the try block has multiple early returns).
            if (_apiService.IsLoggedIn)
                _ = ValidateAllSavedSessionsAsync();
        }
    }

    [RelayCommand]
    private async Task LoginAsync()
    {
        LoggingService.Debug("AUTH", $"LoginAsync started for user: '{Username}'");

        if (string.IsNullOrWhiteSpace(Username) || string.IsNullOrWhiteSpace(Password))
        {
            LoggingService.Debug("AUTH", "Login aborted — username or password field is empty");
            SetStatus("Please enter username and password", "Red");
            return;
        }

        IsLoading = true;
        SetStatus("Logging in...", "Orange");
        LoggingService.Debug("AUTH", "Sending login request to VRChat API");

        try
        {
            var result = await _apiService.LoginAsync(Username, Password);
            LoggingService.Debug("AUTH", $"Login result — Success: {result.Success}, Requires2FA: {result.Requires2FA}, Message: {result.Message}");

            IsLoading = false;

            if (result.Success)
            {
                SetStatus("Login successful!", "Green");
                await SaveCredentialsAndSessionAsync();
                await LoadSavedAccountsAsync();
                await Task.Delay(500);
                LoggingService.Success("AUTH", "Login complete — invoking LoginSuccessful to open main window");
                LoginSuccessful?.Invoke();
            }
            else if (result.Requires2FA)
            {
                LoggingService.Info("AUTH", $"2FA required — prompting user for code. Available types: {string.Join(", ", result.TwoFactorTypes)}");
                AvailableAuthTypes = result.TwoFactorTypes;
                SelectedAuthType = result.TwoFactorTypes.Contains("totp") ? "totp" : result.TwoFactorTypes.First();
                ShowTwoFactor = true;
                SetStatus("Enter your 2FA code", "White");
            }
            else
            {
                SetStatus(result.Message ?? "Login failed", "Red");
            }
        }
        catch (Exception ex)
        {
            LoggingService.Error("AUTH", ex, "Login request threw an exception");
            IsLoading = false;
            SetStatus($"Error: {ex.Message}", "Red");
        }
    }

    [RelayCommand]
    private async Task Verify2FAAsync()
    {
        LoggingService.Debug("AUTH", "Verify2FAAsync called — submitting 2FA code");

        if (string.IsNullOrWhiteSpace(TwoFactorCode))
        {
            SetStatus("Please enter your 2FA code", "Red");
            return;
        }

        if (TwoFactorCode.Length != 6 || !TwoFactorCode.All(char.IsDigit))
        {
            SetStatus("Code must be 6 digits", "Red");
            return;
        }

        IsLoading = true;
        SetStatus("Verifying...", "Orange");

        try
        {
            var result = await _apiService.Verify2FAAsync(TwoFactorCode, SelectedAuthType);
            LoggingService.Debug("AUTH", $"2FA verification result — Success: {result.Success}, Message: {result.Message}");

            IsLoading = false;

            if (result.Success)
            {
                SetStatus("2FA verified!", "Green");
                await SaveCredentialsAndSessionAsync();
                await LoadSavedAccountsAsync();
                await Task.Delay(500);
                LoginSuccessful?.Invoke();
            }
            else
            {
                SetStatus(result.Message ?? "Invalid code", "Red");
                TwoFactorCode = "";
            }
        }
        catch (Exception ex)
        {
            LoggingService.Error("AUTH", ex, "2FA verification threw an exception");
            IsLoading = false;
            SetStatus($"Error: {ex.Message}", "Red");
        }
    }

    /// <summary>
    /// Background task: validates the stored session cookie for every saved account that isn't
    /// the currently active one.  Updates <see cref="SavedVrChatAccount.SessionStatus"/> so the
    /// UI can show a warning badge on accounts that need re-authentication.
    /// </summary>
    public async Task ValidateAllSavedSessionsAsync()
    {
        try
        {
            var reg = await GetRegistryAsync();
            var activeId = _apiService.CurrentUserId;

            foreach (var account in reg.Accounts)
            {
                // Skip the account we're already logged into
                if (string.Equals(account.UserId, activeId, StringComparison.Ordinal))
                {
                    UpdateAccountStatus(account.UserId, AccountSessionStatus.Ok);
                    continue;
                }

                var sessionKey = VrChatAccountStorageKeys.SessionFor(account.UserId);
                var session = await _cacheService.LoadAsync<CachedSession>(sessionKey);

                if (session == null || string.IsNullOrEmpty(session.AuthCookie))
                {
                    // No session on disk at all
                    UpdateAccountStatus(account.UserId, AccountSessionStatus.NeedsManualAuth);
                    continue;
                }

                // Probe the cookie with a lightweight dedicated HttpClient (don't disturb the main one)
                var cookieOk = await ProbeSessionCookieAsync(session.AuthCookie, session.TwoFactorAuth);

                if (cookieOk)
                {
                    UpdateAccountStatus(account.UserId, AccountSessionStatus.Ok);
                    LoggingService.Debug("AUTH", $"Session OK for {account.DisplayName ?? account.LoginUsername}");
                    continue;
                }

                // Cookie is dead — can we silently recover?
                var credJson = await _cacheService.LoadSecureAsync(VrChatAccountStorageKeys.CredentialsFor(account.UserId));
                if (string.IsNullOrEmpty(credJson))
                    credJson = await _cacheService.LoadSecureAsync("credentials");

                CachedCredentials? creds = null;
                if (!string.IsNullOrEmpty(credJson))
                {
                    try { creds = System.Text.Json.JsonSerializer.Deserialize<CachedCredentials>(credJson); } catch { }
                }

                // Only treat the credentials as valid for THIS account
                if (creds != null && !string.IsNullOrEmpty(creds.Password) &&
                    creds.Username.Equals(account.LoginUsername, StringComparison.OrdinalIgnoreCase))
                {
                    // Try a background silent re-login via a temporary API service instance
                    // (We can't call LoginAsync on the shared _apiService — it would overwrite the active session)
                    var silentOk = await TrySilentBackgroundReLoginAsync(account, creds.Password, session.TwoFactorAuth);
                    if (silentOk)
                    {
                        UpdateAccountStatus(account.UserId, AccountSessionStatus.Ok);
                        LoggingService.Success("AUTH", $"Silently re-logged in {account.DisplayName ?? account.LoginUsername} — session refreshed");
                    }
                    else
                    {
                        UpdateAccountStatus(account.UserId, AccountSessionStatus.NeedsManualAuth);
                        LoggingService.Warn("AUTH", $"Silent re-login failed for {account.DisplayName ?? account.LoginUsername} — needs manual authentication (likely 2FA required)");
                    }
                }
                else
                {
                    UpdateAccountStatus(account.UserId, AccountSessionStatus.NeedsManualAuth);
                    LoggingService.Warn("AUTH", $"{account.DisplayName ?? account.LoginUsername}: session expired and no stored credentials — manual login required");
                }
            }

            // Refresh the account list on the UI thread so status badges update
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                _ = LoadSavedAccountsAsync());
        }
        catch (Exception ex)
        {
            LoggingService.Error("AUTH", ex, "Background session validation failed");
        }
    }

    private void UpdateAccountStatus(string userId, AccountSessionStatus status)
    {
        // PropertyChanged must fire on the UI thread for WPF DataTriggers to re-evaluate
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            var account = SavedAccounts.FirstOrDefault(a => a.UserId == userId);
            if (account != null)
                account.SessionStatus = status;
        });
    }

    /// <summary>Sends a GET auth/user with the given cookies using a throw-away HttpClient. Returns true if VRChat accepts the session.</summary>
    private static async Task<bool> ProbeSessionCookieAsync(string authCookie, string? twoFactorCookie)
    {
        try
        {
            const string probeUrl = "https://api.vrchat.cloud/api/1/auth/user?apiKey=JlE5Jldo5Jibnk5O5hTx6XVqsJu4WJ26";
            using var handler = new System.Net.Http.HttpClientHandler { UseCookies = false };
            using var client = new System.Net.Http.HttpClient(handler);
            client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");

            var cookies = $"auth={authCookie}";
            if (!string.IsNullOrEmpty(twoFactorCookie))
                cookies += $"; twoFactorAuth={twoFactorCookie}";
            client.DefaultRequestHeaders.Add("Cookie", cookies);

            var response = await client.GetAsync(probeUrl);
            if (!response.IsSuccessStatusCode) return false;

            var body = await response.Content.ReadAsStringAsync();
            var doc = System.Text.Json.JsonDocument.Parse(body);
            // If requiresTwoFactorAuth is present the session is only partially valid
            return !doc.RootElement.TryGetProperty("requiresTwoFactorAuth", out _);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Attempts a silent username+password login for a background account without disturbing the active session.
    /// On success, refreshes that account's stored session cookie.
    /// </summary>
    private async Task<bool> TrySilentBackgroundReLoginAsync(SavedVrChatAccount account, string password, string? existingTwoFactorCookie)
    {
        try
        {
            const string baseUrl = "https://api.vrchat.cloud/api/1/";
            const string apiKey  = "JlE5Jldo5Jibnk5O5hTx6XVqsJu4WJ26";

            var cookieContainer = new System.Net.CookieContainer();
            using var handler = new System.Net.Http.HttpClientHandler
            {
                CookieContainer = cookieContainer,
                UseCookies = true,
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
            };
            using var client = new System.Net.Http.HttpClient(handler) { BaseAddress = new Uri(baseUrl) };
            client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");

            // Inject the existing 2FA cookie so VRChat may skip the 2FA prompt
            if (!string.IsNullOrEmpty(existingTwoFactorCookie))
                cookieContainer.Add(new Uri(baseUrl), new System.Net.Cookie("twoFactorAuth", existingTwoFactorCookie, "/", ".vrchat.cloud"));

            var credentials = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{account.LoginUsername}:{password}"));
            var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, $"auth/user?apiKey={apiKey}");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", credentials);

            var response = await client.SendAsync(request);
            if (!response.IsSuccessStatusCode) return false;

            var body = await response.Content.ReadAsStringAsync();
            var doc  = System.Text.Json.JsonDocument.Parse(body);

            // If 2FA is required and the cookie didn't bypass it, we can't proceed silently
            if (doc.RootElement.TryGetProperty("requiresTwoFactorAuth", out _))
                return false;

            // Success — grab the new auth cookie and persist it
            var newAuth = string.Empty;
            foreach (System.Net.Cookie c in cookieContainer.GetCookies(new Uri(baseUrl)))
            {
                if (c.Name == "auth") { newAuth = c.Value; break; }
            }

            if (string.IsNullOrEmpty(newAuth)) return false;

            var newTwoFactor = existingTwoFactorCookie; // reuse since VRChat accepted it
            var session = new CachedSession
            {
                AuthCookie    = newAuth,
                TwoFactorAuth = newTwoFactor,
                ExpiresAt     = DateTime.UtcNow.AddDays(7),
                UserId        = account.UserId,
                DisplayName   = account.DisplayName ?? account.LoginUsername
            };

            await _cacheService.SaveAsync(VrChatAccountStorageKeys.SessionFor(account.UserId), session);
            LoggingService.Success("AUTH", $"Refreshed session for {account.DisplayName ?? account.LoginUsername} — new cookie saved");
            return true;
        }
        catch (Exception ex)
        {
            LoggingService.Warn("AUTH", $"Background re-login for {account.LoginUsername} failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Writes the active VRChat session (and remembered credentials if applicable) before switching away from the main window.</summary>
    public Task PersistCurrentAccountCacheAsync() => SaveCredentialsAndSessionAsync();

    /// <summary>Persists the full account registry (e.g. after changing per-account settings like IsPausedForInviting).</summary>
    public async Task PersistAccountRegistryAsync()
    {
        // Sync the in-memory SavedAccounts back into the registry before saving
        var reg = await GetRegistryAsync();
        foreach (var uiAccount in SavedAccounts)
        {
            var stored = reg.Accounts.FirstOrDefault(a => a.UserId == uiAccount.UserId);
            if (stored != null)
            {
                stored.IsPausedForInviting  = uiAccount.IsPausedForInviting;
                stored.VrchatProfileSlot    = uiAccount.VrchatProfileSlot;
                stored.EmailLabel           = uiAccount.EmailLabel;
                stored.TrustRank            = uiAccount.TrustRank;
                stored.LastRefreshedAtUtc   = uiAccount.LastRefreshedAtUtc;
                stored.CurrentStatus        = uiAccount.CurrentStatus;
                stored.StatusDescription    = uiAccount.StatusDescription;
            }
        }
        await SaveRegistryAsync(reg);
    }

    /// <summary>Restores another saved account while the main window is open. Returns true if the session was restored.</summary>
    public Task<bool> TrySwitchToSavedAccountFromMainAsync(SavedVrChatAccount? account)
    {
        if (account == null || string.IsNullOrWhiteSpace(account.UserId))
            return Task.FromResult(false);
        if (string.Equals(account.UserId, _apiService.CurrentUserId, StringComparison.Ordinal))
            return Task.FromResult(true);

        return ExecuteSavedAccountSwitchAsync(account, forMainWindow: true);
    }

    [RelayCommand]
    private async Task SwitchSavedAccountAsync(SavedVrChatAccount? account)
    {
        await ExecuteSavedAccountSwitchAsync(account, forMainWindow: false);
    }

    private async Task<bool> ExecuteSavedAccountSwitchAsync(SavedVrChatAccount? account, bool forMainWindow)
    {
        if (account == null || string.IsNullOrWhiteSpace(account.UserId))
            return false;

        if (forMainWindow)
            await PersistCurrentAccountCacheAsync();

        IsLoading = true;
        if (!forMainWindow)
            SetStatus($"Switching to {account.DisplayName ?? account.LoginUsername}...", "Orange");

        try
        {
            _apiService.PrepareForAccountSwitch();
            Username = account.LoginUsername;
            Password = "";
            ShowTwoFactor = false;
            TwoFactorCode = "";

            await TryLoadRememberedPasswordForAsync(account.UserId);

            var sessionKey = VrChatAccountStorageKeys.SessionFor(account.UserId);
            var cachedSession = await _cacheService.LoadAsync<CachedSession>(sessionKey);
            if (cachedSession != null && !string.IsNullOrEmpty(cachedSession.AuthCookie))
            {
                // Load credentials first so RestoreSessionAsync can silently re-login on IP change
                await TryLoadRememberedPasswordForAsync(account.UserId);

                var result = await _apiService.RestoreSessionAsync(
                    cachedSession.AuthCookie, cachedSession.TwoFactorAuth,
                    username: Username, password: Password);
                if (result.Success)
                {
                    await TouchAccountAsync(account.UserId, Username);
                    // Persist fresh cookies in case the session was silently renewed
                    await SaveCredentialsAndSessionAsync();
                    await LoadSavedAccountsAsync();
                    if (!forMainWindow)
                    {
                        SetStatus($"Welcome back, {result.DisplayName}!", "Green");
                        await Task.Delay(500);
                        LoginSuccessful?.Invoke();
                    }

                    return true;
                }

                await _cacheService.DeleteAsync(sessionKey);
            }
            
            // If session restore failed (or no session existed) but we have the password, try to log in silently
            if (!string.IsNullOrEmpty(Username) && !string.IsNullOrEmpty(Password))
            {
                LoggingService.Info("AUTH", $"Session restore failed — attempting silent login for {Username}");
                await LoginAsync();
                
                if (_apiService.IsLoggedIn)
                {
                    return true;
                }
            }

            if (!forMainWindow && !_apiService.IsLoggedIn)
            {
                SetStatus("Session expired and auto-login failed — enter password to sign in again.", "Orange");
            }
        }
        finally
        {
            IsLoading = false;
            await LoadSavedAccountsAsync();
        }

        return false;
    }

    [RelayCommand]
    private async Task RemoveSavedAccountAsync(SavedVrChatAccount? account)
    {
        if (account == null || string.IsNullOrWhiteSpace(account.UserId))
            return;

        var reg = await GetRegistryAsync();
        reg.Accounts.RemoveAll(a => a.UserId == account.UserId);
        if (reg.LastActiveUserId == account.UserId)
            reg.LastActiveUserId = reg.Accounts.OrderByDescending(a => a.LastUsedAtUtc).FirstOrDefault()?.UserId;

        await _cacheService.DeleteAsync(VrChatAccountStorageKeys.SessionFor(account.UserId));
        await _cacheService.DeleteAsync(VrChatAccountStorageKeys.CredentialsFor(account.UserId));
        await SaveRegistryAsync(reg);
        await LoadSavedAccountsAsync();

        if (Username.Equals(account.LoginUsername, StringComparison.OrdinalIgnoreCase))
        {
            Username = "";
            Password = "";
        }

        SetStatus("Removed saved account.", "Green");
    }

    [RelayCommand]
    private void BackToLogin()
    {
        ShowTwoFactor = false;
        TwoFactorCode = "";
        SetStatus("", "White");
    }

    [RelayCommand]
    private void ToggleShowPassword()
    {
        ShowPassword = !ShowPassword;
    }

    /// <summary>Full sign-out data wipe for all saved accounts (sessions + registry). Does not clear group tool settings.</summary>
    [RelayCommand]
    private async Task ClearSavedDataAsync()
    {
        var reg = await GetRegistryAsync();
        foreach (var a in reg.Accounts)
        {
            await _cacheService.DeleteAsync(VrChatAccountStorageKeys.SessionFor(a.UserId));
            await _cacheService.DeleteAsync(VrChatAccountStorageKeys.CredentialsFor(a.UserId));
        }

        await _cacheService.DeleteAsync(VrChatAccountRegistry.CacheKey);
        await _cacheService.DeleteAsync("session");
        await _cacheService.DeleteAsync("credentials");

        Username = "";
        Password = "";
        RememberMe = false;
        SavedAccounts.Clear();
        SetStatus("All saved accounts cleared", "Green");
    }

    /// <summary>Remove only the current VRChat user from saved sessions (used from main window logout).</summary>
    public async Task RemoveCurrentAccountFromSavedAsync()
    {
        var userId = _apiService.CurrentUserId;
        if (string.IsNullOrWhiteSpace(userId))
            return;

        var reg = await GetRegistryAsync();
        reg.Accounts.RemoveAll(a => a.UserId == userId);
        if (reg.LastActiveUserId == userId)
            reg.LastActiveUserId = reg.Accounts.OrderByDescending(a => a.LastUsedAtUtc).FirstOrDefault()?.UserId;

        await _cacheService.DeleteAsync(VrChatAccountStorageKeys.SessionFor(userId));
        await _cacheService.DeleteAsync(VrChatAccountStorageKeys.CredentialsFor(userId));
        await SaveRegistryAsync(reg);
    }

    private async Task SaveCredentialsAndSessionAsync()
    {
        try
        {
            var userId = _apiService.CurrentUserId ?? "";
            if (string.IsNullOrWhiteSpace(userId))
            {
                LoggingService.Warn("AUTH", "Cannot save session — no current user ID available");
                return;
            }

            if (RememberMe)
            {
                var credentials = new CachedCredentials
                {
                    Username = Username,
                    Password = Password
                };
                var json = System.Text.Json.JsonSerializer.Serialize(credentials);
                await _cacheService.SaveSecureAsync(VrChatAccountStorageKeys.CredentialsFor(userId), json);
                await _cacheService.SaveSecureAsync("credentials", json);
                LoggingService.Debug("AUTH", "Credentials saved securely (per-account and legacy key)");
            }
            else
            {
                await _cacheService.DeleteAsync(VrChatAccountStorageKeys.CredentialsFor(userId));
                await _cacheService.DeleteAsync("credentials");
            }

            var authCookie = _apiService.GetAuthCookie();
            var twoFactorCookie = _apiService.GetTwoFactorCookie();

            if (!string.IsNullOrEmpty(authCookie))
            {
                var session = new CachedSession
                {
                    AuthCookie = authCookie,
                    TwoFactorAuth = twoFactorCookie,
                    ExpiresAt = DateTime.UtcNow.AddDays(7),
                    UserId = userId,
                    DisplayName = _apiService.CurrentUserDisplayName ?? ""
                };
                await _cacheService.SaveAsync(VrChatAccountStorageKeys.SessionFor(userId), session);
                await _cacheService.SaveAsync("session", session);
                LoggingService.Debug("AUTH", "Auth session cookie saved (per-account and legacy key)");
            }

            await UpsertAccountRegistryAsync(userId, Username, _apiService.CurrentUserDisplayName, RememberMe);
        }
        catch (Exception ex)
        {
            LoggingService.Error("AUTH", ex, "Failed to save credentials and session to cache");
        }
    }

    private async Task<VrChatAccountRegistry> GetRegistryAsync()
    {
        return await _cacheService.LoadAsync<VrChatAccountRegistry>(VrChatAccountRegistry.CacheKey)
 ?? new VrChatAccountRegistry();
    }

    private async Task SaveRegistryAsync(VrChatAccountRegistry reg)
    {
        await _cacheService.SaveAsync(VrChatAccountRegistry.CacheKey, reg);
    }

    private async Task UpsertAccountRegistryAsync(string userId, string loginUsername, string? displayName, bool hasRemembered)
    {
        var reg = await GetRegistryAsync();
        var existing = reg.Accounts.FirstOrDefault(a => a.UserId == userId);
        if (existing == null)
        {
            existing = new SavedVrChatAccount { UserId = userId, LoginUsername = loginUsername };
            reg.Accounts.Add(existing);
        }

        existing.LoginUsername = loginUsername;
        existing.DisplayName = displayName;
        existing.LastUsedAtUtc = DateTime.UtcNow;
        existing.HasRememberedCredentials = hasRemembered;
        reg.LastActiveUserId = userId;

        await SaveRegistryAsync(reg);
    }

    private async Task TouchAccountAsync(string userId, string loginUsername)
    {
        var reg = await GetRegistryAsync();
        var existing = reg.Accounts.FirstOrDefault(a => a.UserId == userId);
        if (existing != null)
        {
            existing.LastUsedAtUtc = DateTime.UtcNow;
            if (!string.IsNullOrWhiteSpace(loginUsername))
                existing.LoginUsername = loginUsername;
        }
        reg.LastActiveUserId = userId;
        await SaveRegistryAsync(reg);
    }

    private async Task TryLoadRememberedPasswordForAsync(string userId)
    {
        var credJson = await _cacheService.LoadSecureAsync(VrChatAccountStorageKeys.CredentialsFor(userId));
        if (string.IsNullOrEmpty(credJson))
            credJson = await _cacheService.LoadSecureAsync("credentials");

        if (string.IsNullOrEmpty(credJson))
            return;

        var credentials = System.Text.Json.JsonSerializer.Deserialize<CachedCredentials>(credJson);
        if (credentials == null || string.IsNullOrEmpty(credentials.Username))
            return;

        if (credentials.Username.Equals(Username, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(Username))
        {
            Username = credentials.Username;
            Password = credentials.Password;
            RememberMe = true;
        }
    }

    private async Task MigrateLegacySingleAccountCacheAsync()
    {
        var reg = await GetRegistryAsync();
        if (reg.Accounts.Count > 0)
            return;

        var legacySession = await _cacheService.LoadAsync<CachedSession>("session");
        if (legacySession == null || string.IsNullOrEmpty(legacySession.AuthCookie) ||
            string.IsNullOrWhiteSpace(legacySession.UserId))
            return;

        var userId = legacySession.UserId!;
        await _cacheService.SaveAsync(VrChatAccountStorageKeys.SessionFor(userId), legacySession);

        var entry = new SavedVrChatAccount
        {
            UserId = userId,
            LoginUsername = "",
            DisplayName = legacySession.DisplayName,
            LastUsedAtUtc = DateTime.UtcNow,
            HasRememberedCredentials = false
        };

        var legacyCreds = await _cacheService.LoadSecureAsync("credentials");
        if (!string.IsNullOrEmpty(legacyCreds))
        {
            var c = System.Text.Json.JsonSerializer.Deserialize<CachedCredentials>(legacyCreds);
            if (c != null && !string.IsNullOrEmpty(c.Username))
            {
                entry.LoginUsername = c.Username;
                entry.HasRememberedCredentials = true;
                await _cacheService.SaveSecureAsync(VrChatAccountStorageKeys.CredentialsFor(userId), legacyCreds);
            }
        }

        reg.Accounts.Add(entry);
        reg.LastActiveUserId = userId;
        await SaveRegistryAsync(reg);
        LoggingService.Info("AUTH", "Migrated legacy single-account session to the multi-account registry");
    }

    private void SetStatus(string message, string color)
    {
        LoggingService.Debug("AUTH", $"Status updated: {message}");
        StatusMessage = message;
        StatusColor = color;
    }
}
