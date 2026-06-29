using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace VRCGroupTools.Services;

public interface IVRChatApiService
{
    bool IsLoggedIn { get; }
    string? CurrentUserId { get; }
    string? CurrentUserDisplayName { get; }
    string? CurrentUserProfilePicUrl { get; }
    string? CurrentGroupId { get; set; }
    Task<LoginResult> LoginAsync(string username, string password, bool keep2FACookie = false);
    Task<LoginResult> Verify2FAAsync(string code, string authType);
    Task<LoginResult> RestoreSessionAsync(string authCookie, string? twoFactorCookie, string? username = null, string? password = null);
    Task<List<GroupMember>> GetGroupMembersAsync(string groupId, Action<int, int>? progressCallback = null, List<HttpClient>? burstClients = null);
    Task<List<GroupBanEntry>> GetGroupBansAsync(string groupId, Action<int, int>? progressCallback = null);
    Task<GroupInfo?> GetGroupAsync(string groupId);
    Task<bool> SendGroupInviteAsync(
        string groupId,
        string userId,
        CancellationToken cancellationToken = default,
        Func<bool>? shouldAbortRateLimitBackoff = null,
        Func<bool>? isInviteQueuePaused = null,
        Action<bool>? onRateLimitWaitingChanged = null);
    Task<(bool Success, string? ErrorReason)> SendGroupInviteWithReasonAsync(
        string groupId,
        string userId,
        CancellationToken cancellationToken = default,
        Func<bool>? shouldAbortRateLimitBackoff = null,
        Func<bool>? isInviteQueuePaused = null,
        Action<bool>? onRateLimitWaitingChanged = null);
    Task<List<GroupInviteSent>> GetGroupInvitesSentAsync(string groupId, Action<int, int>? progressCallback = null, List<HttpClient>? burstClients = null);
    Task<GroupPostResult?> CreateGroupPostAsync(string groupId, string title, string text, IEnumerable<string>? roleIds = null, string visibility = "public", bool sendNotification = true, string? imageId = null);
    Task<UserDetails?> GetUserAsync(string userId);
    Task<List<UserSearchResult>> SearchUsersAsync(string query);
    Task<WorldInfo?> GetWorldAsync(string worldId);
    Task<List<WorldInfo>> SearchWorldsAsync(string query, int n = 20, int offset = 0, string sort = "relevance");
    Task<bool> SelfInviteAsync(string worldId, string instanceId, string? shortName = null, string? userId = null);
    Task<InstanceCreateResult?> CreateInstanceAsync(
        string worldId,
        string region,
        string groupId,
        string groupAccessType,
        bool ageGate,
        bool queueEnabled,
        string? displayName = null,
        string? shortName = null,
        bool canRequestInvite = false,
        IEnumerable<string>? roleIds = null,
        string type = "group");
    Task<GroupMemberApiResult?> GetGroupMemberAsync(string groupId, string userId);
    Task<List<GroupRole>> GetGroupRolesAsync(string groupId);
    Task<List<string>> GetGroupMemberRolesAsync(string groupId, string userId);
    Task<bool> AssignGroupRoleAsync(string groupId, string userId, string roleId);
    Task<bool> RemoveGroupRoleAsync(string groupId, string userId, string roleId);
    Task<bool> RemoveGroupMemberRoleAsync(string groupId, string userId, string roleId);
    Task<GroupRole?> CreateGroupRoleAsync(string groupId, string name, string? description = null);
    Task<bool> JoinGroupAsync(string groupId);
    Task<bool> KickGroupMemberAsync(string groupId, string userId, string? reason = null, string? description = null);
    Task<bool> BanGroupMemberAsync(string groupId, string userId, string? reason = null, string? description = null);
    Task<bool> WarnUserAsync(string groupId, string userId, string reason, string? description = null);
    Task<bool> UnbanGroupMemberAsync(string groupId, string oderId);
    Task<JsonElement?> GetGroupAuditLogsAsync(string groupId, int count = 100, int offset = 0);
    Task<List<GroupInfo>> GetMyManageableGroupsAsync();
    Task<string?> UploadImageAsync(string filePath);
    Task<GroupCalendarEvent?> CreateGroupEventAsync(string groupId, GroupEventCreateRequest request);
    Task<List<GroupCalendarEvent>> GetGroupEventsAsync(string groupId);
    Task<bool> DeleteGroupEventAsync(string groupId, string eventId);
    Task<List<GroupPost>> GetGroupPostsAsync(string groupId, int n = 60, int offset = 0, bool publicOnly = false);
    Task<bool> DeleteGroupPostAsync(string groupId, string postId);
    Task<GroupPost?> UpdateGroupPostAsync(string groupId, string postId, string title, string text, string visibility = "public", bool sendNotification = false);
    Task<List<FriendInfo>> GetFriendsAsync(bool onlineOnly = false, int n = 100, int offset = 0);
    Task<InstanceDetails?> GetInstanceAsync(string worldId, string instanceId);
    Task<bool> InviteUserToInstanceAsync(string userId, string worldId, string instanceId);
    Task<List<GroupJoinRequest>> GetGroupJoinRequestsAsync(string groupId);
    Task<bool> RespondToGroupJoinRequestAsync(string groupId, string userId, string action);
    Task<List<GroupInstanceDetails>> GetGroupInstancesAsync(string groupId);
    Task<bool> DeleteGroupInstanceAsync(string groupId, string instanceId);
    string? GetAuthCookie();
    string? GetTwoFactorCookie();
    /// <summary>Clears auth cookies and user identity. Preserves CurrentGroupId for shared app context.</summary>
    void ClearAuthenticationState();
    /// <summary>Same as <see cref="ClearAuthenticationState"/> (explicit name for account switching).</summary>
    void PrepareForAccountSwitch();
    void Logout();
    /// <summary>Probes the primary account session to check if it is currently rate-limited (HTTP 429).</summary>
    Task<bool> IsRateLimitedAsync();
}

public class InstanceCreateResult
{
    public string? Location { get; set; }
    public string? WorldId { get; set; }
    public string? InstanceId { get; set; }
    public string? ShortName { get; set; }
    public string? SecureName { get; set; }
    public string? DisplayName { get; set; }
}

public class GroupInstanceDetails
{
    public string InstanceId { get; set; } = string.Empty;
    public string WorldId { get; set; } = string.Empty;
    public string WorldName { get; set; } = string.Empty;
    public string Region { get; set; } = string.Empty;
    public bool AgeGated { get; set; }
    public int UserCount { get; set; }
    public string OwnerId { get; set; } = string.Empty;
    public string OwnerName { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public string? AccessType { get; set; }
    public bool QueueEnabled { get; set; }
}

public class GroupInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? ShortCode { get; set; }
    public string? Description { get; set; }
    public int MemberCount { get; set; }
    public int OnlineCount { get; set; }
    public string? IconUrl { get; set; }
    public string? BannerUrl { get; set; }
    public string? Privacy { get; set; }
    public string? OwnerId { get; set; }
    public DateTime? CreatedAt { get; set; }
    public List<string> Links { get; set; } = [];
    public List<string> Rules { get; set; } = [];
    public List<string> GalleryImageUrls { get; set; } = [];
}

public class GroupPostResult
{
    public string? Id { get; set; }
    public string? Title { get; set; }
    public string? Text { get; set; }
    public string? Visibility { get; set; }
    public string? ImageId { get; set; }
}

public class GroupInviteSent
{
    public string UserId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
}

public class GroupPost
{
    public string Id { get; set; } = string.Empty;
    public string GroupId { get; set; } = string.Empty;
    public string AuthorId { get; set; } = string.Empty;
    public string? EditorId { get; set; }
    public string Visibility { get; set; } = "public";
    public List<string> RoleIds { get; set; } = [];
    public string Title { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public string? ImageId { get; set; }
    public string? ImageUrl { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public class VRChatApiService : IVRChatApiService
{
    private const string BaseUrl = "https://api.vrchat.cloud/api/1";
    private const string ApiKey = "JlE5Jldo5Jibnk5O5hTx6XVqsJu4WJ26";
    private const int RateLimitDelayMs = 100;

    private readonly HttpClient _httpClient;
    private readonly CookieContainer _cookieContainer;
    private const int LogBodyLimit = 2000; // avoid flooding logs
    private readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };
    private string? _authToken;
    private string? _twoFactorToken;
    private DateTime _lastRequestTime = DateTime.MinValue;

    public bool IsLoggedIn { get; private set; }
    public string? CurrentUserId { get; private set; }
    public string? CurrentUserDisplayName { get; private set; }
    public string? CurrentUserProfilePicUrl { get; private set; }
    public string? CurrentGroupId { get; set; }

    public VRChatApiService()
    {
        _cookieContainer = new CookieContainer();
        _cookieContainer.Add(new Uri(BaseUrl), new Cookie("mac", GetMacAddress(), "/", ".vrchat.cloud"));
        var handler = new HttpClientHandler
        {
            CookieContainer = _cookieContainer,
            UseCookies = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };

        _httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri(BaseUrl + "/")
        };

        // VRChat requires a proper User-Agent
        _httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
        _httpClient.DefaultRequestHeaders.Add("Accept", "application/json");
    }

    private string GetMacAddress()
    {
        try
        {
            var appDataPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VRCGroupTools");
            Directory.CreateDirectory(appDataPath);
            var macFilePath = Path.Combine(appDataPath, "mac.txt");

            if (File.Exists(macFilePath))
            {
                var existingMac = File.ReadAllText(macFilePath).Trim();
                if (!string.IsNullOrWhiteSpace(existingMac))
                {
                    return existingMac;
                }
            }

            var newMac = Guid.NewGuid().ToString();
            File.WriteAllText(macFilePath, newMac);
            return newMac;
        }
        catch
        {
            return "vrcgt_default_mac";
        }
    }

    private async Task RateLimitAsync()
    {
        var elapsed = DateTime.Now - _lastRequestTime;
        if (elapsed.TotalMilliseconds < RateLimitDelayMs)
        {
            await Task.Delay(RateLimitDelayMs - (int)elapsed.TotalMilliseconds);
        }
        _lastRequestTime = DateTime.Now;
    }

    private static DateTime _burstRateLimitResetTime = DateTime.MinValue;
    private static readonly SemaphoreSlim _burstPacingSemaphore = new(1, 1);

    private async Task WaitForBurstPacingAsync(HttpClient client, int index)
    {
        while (true)
        {
            var now = DateTime.Now;
            var reset = _burstRateLimitResetTime;
            if (now < reset)
            {
                var waitTime = reset - now;
                await Task.Delay(waitTime);
                await Task.Delay(index * 500); // Stagger wakeups
            }
            else
            {
                break;
            }
        }

        await _burstPacingSemaphore.WaitAsync();
        try
        {
            if (client == _httpClient)
            {
                await RateLimitAsync();
            }
            else
            {
                await Task.Delay(250); // Inter-request pacing across burst clients
            }
        }
        finally
        {
            _burstPacingSemaphore.Release();
        }
    }

    private async Task<HttpResponseMessage> SendJsonAsync(HttpMethod method, string url, object? payload)
    {
        await RateLimitAsync();
        var request = new HttpRequestMessage(method, url);
        if (payload != null)
        {
            var json = JsonConvert.SerializeObject(payload);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        return await _httpClient.SendAsync(request);
    }

    private void LogHttp(string tag, string url, HttpResponseMessage response, string content, string? extra = null)
    {
        var safeUrl = SanitizeUrl(url);
        var status = $"{(int)response.StatusCode} {response.StatusCode}";
        var prefix = extra == null
            ? $"HTTP {response.RequestMessage?.Method} {safeUrl} {status}"
            : $"HTTP {response.RequestMessage?.Method} {safeUrl} {status} ({extra})";

        LoggingService.Debug(tag, prefix);

        if (content != null)
        {
            var truncated = content.Length > LogBodyLimit
                ? content[..LogBodyLimit] + " ... [truncated]"
                : content;
            LoggingService.Trace(tag, $"Body {Math.Min(content.Length, LogBodyLimit)}/{content.Length} chars: {truncated}");
        }
    }

    private static string SanitizeUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return url;
        return url.Replace(ApiKey, "***");
    }

    private static string GetMimeType(string filePath)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            _ => "application/octet-stream"
        };
    }

    public async Task<LoginResult> LoginAsync(string username, string password, bool keep2FACookie = false)
    {
        LoggingService.Debug("API", $"LoginAsync called — user: {username}{(keep2FACookie ? " (keeping 2FA cookie)" : "")}");

        try
        {
            await RateLimitAsync();

            // Preserve the existing 2FA token before clearing state so we can restore it afterwards
            var preserved2FA = keep2FACookie ? _twoFactorToken : null;
            if (!keep2FACookie)
            {
                _twoFactorToken = null;
                // Expire any stored twoFactorAuth cookie so it doesn't interfere
                var existingCookies = _cookieContainer.GetCookies(new Uri(BaseUrl));
                foreach (Cookie c in existingCookies)
                    if (c.Name == "twoFactorAuth") c.Expired = true;
            }

            var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));

            var request = new HttpRequestMessage(HttpMethod.Get, $"auth/user?apiKey={ApiKey}&mac={GetMacAddress()}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);

            var response = await _httpClient.SendAsync(request);
            var content = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                var errorObj = JsonConvert.DeserializeObject<JObject>(content);
                // Restore 2FA token so the caller can still use it
                if (keep2FACookie && preserved2FA != null) _twoFactorToken = preserved2FA;
                return new LoginResult
                {
                    Success = false,
                    Message = errorObj?["error"]?["message"]?.ToString() ?? "Login failed"
                };
            }

            var data = JsonConvert.DeserializeObject<JObject>(content);

            // Check for 2FA requirement
            if (data?["requiresTwoFactorAuth"] != null)
            {
                var types = data["requiresTwoFactorAuth"]!.ToObject<List<string>>() ?? [];

                // If we have the 2FA cookie, re-inject it and retry auth/user to bypass the prompt
                if (keep2FACookie && !string.IsNullOrEmpty(preserved2FA))
                {
                    LoggingService.Debug("API", "2FA challenge detected but preserved cookie found — re-injecting and retrying auth");
                    _twoFactorToken = preserved2FA;
                    _cookieContainer.Add(new Uri(BaseUrl),
                        new Cookie("twoFactorAuth", preserved2FA, "/", ".vrchat.cloud"));

                    await RateLimitAsync();
                    var retryRequest = new HttpRequestMessage(HttpMethod.Get, $"auth/user?apiKey={ApiKey}&mac={GetMacAddress()}");
                    retryRequest.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
                    var retryResponse = await _httpClient.SendAsync(retryRequest);
                    var retryContent = await retryResponse.Content.ReadAsStringAsync();

                    if (retryResponse.IsSuccessStatusCode)
                    {
                        var retryData = JsonConvert.DeserializeObject<JObject>(retryContent);
                        if (retryData?["requiresTwoFactorAuth"] == null)
                        {
                            // Success — the preserved 2FA cookie was accepted
                            data = retryData;
                            goto loginSucceeded;
                        }
                    }
                    LoggingService.Warn("API", "Preserved 2FA cookie was rejected — user must re-authenticate manually");
                }

                LoggingService.Info("API", $"Login requires 2FA — available methods: {string.Join(", ", types)}");
                return new LoginResult
                {
                    Success = false,
                    Requires2FA = true,
                    TwoFactorTypes = types,
                    Message = "2FA required"
                };
            }

            loginSucceeded:
            // Login successful
            CurrentUserId = data?["id"]?.ToString();
            CurrentUserDisplayName = data?["displayName"]?.ToString();
            // Prefer userIcon over avatar thumbnail
            CurrentUserProfilePicUrl = data?["userIcon"]?.ToString();
            if (string.IsNullOrEmpty(CurrentUserProfilePicUrl))
            {
                CurrentUserProfilePicUrl = data?["currentAvatarThumbnailImageUrl"]?.ToString()
                    ?? data?["currentAvatarImageUrl"]?.ToString();
            }
            IsLoggedIn = true;
            LoggingService.Success("API", $"Login successful — user: {CurrentUserDisplayName} ({CurrentUserId})");

            // Store auth cookie
            var cookies = _cookieContainer.GetCookies(new Uri(BaseUrl));
            foreach (Cookie cookie in cookies)
            {
                if (cookie.Name == "auth")
                {
                    _authToken = cookie.Value;
                    break;
                }
            }

            return new LoginResult
            {
                Success = true,
                UserId = CurrentUserId,
                DisplayName = CurrentUserDisplayName,
                Message = "Login successful"
            };
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, "LoginAsync threw an unexpected exception");
            return new LoginResult
            {
                Success = false,
                Message = $"Connection error: {ex.Message}"
            };
        }
    }

    public async Task<LoginResult> Verify2FAAsync(string code, string authType)
    {
        try
        {
            await RateLimitAsync();

            var endpoint = authType switch
            {
                "totp" => "auth/twofactorauth/totp/verify",
                "otp" => "auth/twofactorauth/otp/verify",
                "emailotp" => "auth/twofactorauth/emailotp/verify",
                _ => "auth/twofactorauth/totp/verify"
            };

            var payload = JsonConvert.SerializeObject(new { code });
            var request = new HttpRequestMessage(HttpMethod.Post, $"{endpoint}?apiKey={ApiKey}&mac={GetMacAddress()}")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };

            var response = await _httpClient.SendAsync(request);
            var content = await response.Content.ReadAsStringAsync();

            LoggingService.Debug("API", $"2FA verification response: {response.StatusCode}");

            if (!response.IsSuccessStatusCode)
            {
                return new LoginResult
                {
                    Success = false,
                    Message = "Invalid 2FA code"
                };
            }

            var data = JsonConvert.DeserializeObject<JObject>(content);
            if (data?["verified"]?.Value<bool>() == true)
            {
                // Now get user info
                await RateLimitAsync();
                var userResponse = await _httpClient.GetAsync($"auth/user?apiKey={ApiKey}&mac={GetMacAddress()}");
                var userContent = await userResponse.Content.ReadAsStringAsync();
                var userData = JsonConvert.DeserializeObject<JObject>(userContent);

                CurrentUserId = userData?["id"]?.ToString();
                CurrentUserDisplayName = userData?["displayName"]?.ToString();
                // Prefer userIcon over avatar thumbnail
                CurrentUserProfilePicUrl = userData?["userIcon"]?.ToString();
                if (string.IsNullOrEmpty(CurrentUserProfilePicUrl))
                {
                    CurrentUserProfilePicUrl = userData?["currentAvatarThumbnailImageUrl"]?.ToString()
                        ?? userData?["currentAvatarImageUrl"]?.ToString();
                }
                IsLoggedIn = true;

                return new LoginResult
                {
                    Success = true,
                    UserId = CurrentUserId,
                    DisplayName = CurrentUserDisplayName,
                    Message = "2FA verified"
                };
            }

            return new LoginResult
            {
                Success = false,
                Message = "Verification failed"
            };
        }
        catch (Exception ex)
        {
            return new LoginResult
            {
                Success = false,
                Message = $"Error: {ex.Message}"
            };
        }
    }

    public async Task<List<GroupMember>> GetGroupMembersAsync(string groupId, Action<int, int>? progressCallback = null, List<HttpClient>? burstClients = null)
    {
        var members = new List<GroupMember>();
        int currentOffset = 0;
        const int limit = 100;
        int total = 0;
        bool hasMore = true;

        var clients = (burstClients != null && burstClients.Count > 0) ? burstClients : new List<HttpClient> { _httpClient };
        int lastPausedAt = 0;
        const int fetchPauseEvery = 4000;
        const int fetchPauseSeconds = 60;

        try
        {
            while (hasMore)
            {
                var tasks = new List<Task>();
                var batchResults = new List<GroupMember>[clients.Count];
                var gotFewerThanLimit = false;

                for (int i = 0; i < clients.Count; i++)
                {
                    if (!hasMore) break;
                    
                    int offset = currentOffset;
                    currentOffset += limit;

                    var client = clients[i];
                    int index = i;

                    tasks.Add(Task.Run(async () => 
                    {
                        int rateLimitRetries = 0;
                        while (true)
                        {
                            await WaitForBurstPacingAsync(client, index);

                            var url = $"groups/{groupId}/members?apiKey={ApiKey}&n={limit}&offset={offset}";
                            var response = await client.GetAsync(url);

                            if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                            {
                                LoggingService.Warn("API", $"[GetGroupMembers] Rate limited (HTTP 429) for group {groupId}.");
                                rateLimitRetries++;
                                if (rateLimitRetries >= 5)
                                {
                                    hasMore = false;
                                    break;
                                }
                                if (DateTime.Now > _burstRateLimitResetTime)
                                {
                                    _burstRateLimitResetTime = DateTime.Now.AddSeconds(60);
                                }
                                await Task.Delay(TimeSpan.FromSeconds(60));
                                continue;
                            }
                            rateLimitRetries = 0; // reset on success

                            int transientFailures = 0;
                            if ((int)response.StatusCode >= 500)
                            {
                                transientFailures++;
                                if (transientFailures >= 3) break;
                                await Task.Delay(TimeSpan.FromSeconds(5));
                                continue;
                            }

                            if (!response.IsSuccessStatusCode)
                            {
                                break;
                            }

                            var content = await response.Content.ReadAsStringAsync();
                            var data = JsonConvert.DeserializeObject<List<JObject>>(content);

                            if (data == null || data.Count == 0)
                            {
                                gotFewerThanLimit = true;
                                break;
                            }

                            var localMembers = new List<GroupMember>();
                            foreach (var memberData in data)
                            {
                                localMembers.Add(new GroupMember
                                {
                                    UserId = memberData["userId"]?.ToString() ?? "",
                                    DisplayName = memberData["user"]?["displayName"]?.ToString() ?? "Unknown",
                                    JoinedAt = memberData["joinedAt"]?.ToString(),
                                    RoleIds = memberData["roleIds"]?.ToObject<List<string>>() ?? []
                                });
                            }

                            batchResults[index] = localMembers;

                            if (data.Count < limit)
                                gotFewerThanLimit = true;

                            break;
                        }
                    }));
                }

                await Task.WhenAll(tasks);

                foreach (var result in batchResults)
                {
                    if (result != null)
                    {
                        members.AddRange(result);
                    }
                }

                total = members.Count;
                progressCallback?.Invoke(total, -1);

                // Proactive cooldown every 4000 records to avoid rate limits
                if (!gotFewerThanLimit && members.Count - lastPausedAt >= fetchPauseEvery)
                {
                    await Task.Delay(TimeSpan.FromSeconds(fetchPauseSeconds));
                    lastPausedAt = members.Count;
                }

                if (gotFewerThanLimit)
                    break;
            }
        }
        catch (Exception ex)
        {
            LoggingService.Error("Members", ex, "GetGroupMembersAsync failed");
        }

        return members;
    }

    public async Task<List<GroupBanEntry>> GetGroupBansAsync(string groupId, Action<int, int>? progressCallback = null)
    {
        var bans = new List<GroupBanEntry>();
        int offset = 0;
        const int limit = 100;

        try
        {
            while (true)
            {
                await RateLimitAsync();

                var response = await _httpClient.GetAsync($"groups/{groupId}/bans?apiKey={ApiKey}&n={limit}&offset={offset}");

                if (!response.IsSuccessStatusCode)
                {
                    LoggingService.Warn("API", $"Failed to fetch group bans page — status: {response.StatusCode}");
                    break;
                }

                var content = await response.Content.ReadAsStringAsync();
                var data = JsonConvert.DeserializeObject<List<JObject>>(content);

                if (data == null || data.Count == 0)
                {
                    break;
                }

                foreach (var banData in data)
                {
                    // Determine if it's an instance ban by checking for instanceId
                    var isInstanceBan = banData["instanceId"] != null && !string.IsNullOrEmpty(banData["instanceId"]?.ToString());

                    // Check if user was a member by looking at the membershipStatus field
                    // If membershipStatus exists and isn't "notMember", they were a member
                    var membershipStatus = banData["membershipStatus"]?.ToString();
                    var wasMember = !string.IsNullOrEmpty(membershipStatus) && membershipStatus != "notMember";

                    var ban = new GroupBanEntry
                    {
                        UserId = banData["userId"]?.ToString() ?? string.Empty,
                        DisplayName = banData["user"]?["displayName"]?.ToString() ?? "Unknown",
                        Reason = banData["reason"]?.ToString() ?? string.Empty,
                        BannedAt = banData["createdAt"]?.ToString(),
                        ExpiresAt = banData["expiresAt"]?.ToString(),
                        IsInstanceBan = isInstanceBan,
                        WasMember = wasMember
                    };
                    bans.Add(ban);
                }

                progressCallback?.Invoke(bans.Count, -1);

                if (data.Count < limit)
                {
                    break;
                }

                offset += limit;
            }
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, "Exception while fetching group bans");
        }

        return bans;
    }

    public async Task<GroupInfo?> GetGroupAsync(string groupId)
    {
        try
        {
            await RateLimitAsync();
            var url = $"groups/{groupId}?apiKey={ApiKey}";
            var response = await _httpClient.GetAsync(url);
            var content = await response.Content.ReadAsStringAsync();
            LogHttp("GROUP", url, response, content);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = JsonConvert.DeserializeObject<JObject>(content);
            if (json == null)
            {
                return null;
            }

            var links = new List<string>();
            if (json["links"] is JArray linkArr)
            {
                foreach (var l in linkArr)
                {
                    if (l.Type == JTokenType.String)
                        links.Add(l.ToString());
                    else if (l.Type == JTokenType.Object)
                    {
                        var linkUrl = l["url"]?.ToString() ?? l["linkUrl"]?.ToString();
                        if (!string.IsNullOrWhiteSpace(linkUrl)) links.Add(linkUrl);
                    }
                }
            }

            var rules = new List<string>();
            if (json["rules"] is JArray ruleArr)
            {
                foreach (var r in ruleArr)
                {
                    if (r.Type == JTokenType.String)
                        rules.Add(r.ToString());
                    else if (r.Type == JTokenType.Object)
                    {
                        var text = r["text"]?.ToString() ?? r["description"]?.ToString();
                        if (!string.IsNullOrWhiteSpace(text)) rules.Add(text);
                    }
                }
            }

            var gallery = new List<string>();
            if (json["gallery"] is JArray galArr)
            {
                foreach (var g in galArr)
                {
                    if (g.Type == JTokenType.String)
                        gallery.Add(g.ToString());
                    else if (g.Type == JTokenType.Object)
                    {
                        var img = g["imageUrl"]?.ToString() ?? g["url"]?.ToString();
                        if (!string.IsNullOrWhiteSpace(img)) gallery.Add(img);
                    }
                }
            }

            return new GroupInfo
            {
                Id = json["id"]?.ToString() ?? groupId,
                Name = json["name"]?.ToString() ?? string.Empty,
                ShortCode = json["shortCode"]?.ToString(),
                Description = json["description"]?.ToString(),
                MemberCount = json["memberCount"]?.Value<int?>() ?? 0,
                OnlineCount = json["onlineMemberCount"]?.Value<int?>() ?? 0,
                IconUrl = json["iconUrl"]?.ToString(),
                BannerUrl = json["bannerUrl"]?.ToString(),
                Privacy = json["privacy"]?.ToString(),
                OwnerId = json["ownerId"]?.ToString(),
                CreatedAt = json["createdAt"]?.Value<DateTime?>(),
                Links = links,
                Rules = rules,
                GalleryImageUrls = gallery
            };
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"GetGroupAsync exception for group {groupId}");
            return null;
        }
    }

    public async Task<List<GroupInfo>> GetMyManageableGroupsAsync()
    {
        var manageableGroups = new List<GroupInfo>();
        var processedGroupIds = new HashSet<string>(); // Track processed groups to avoid duplicates

        try
        {
            // Get the current user's ID
            await RateLimitAsync();
            var userResponse = await _httpClient.GetAsync($"auth/user?apiKey={ApiKey}&mac={GetMacAddress()}");

            if (!userResponse.IsSuccessStatusCode)
            {
                LoggingService.Debug("API", $"Failed to get user info: {userResponse.StatusCode}");
                return manageableGroups;
            }

            var userContent = await userResponse.Content.ReadAsStringAsync();
            var userData = JsonConvert.DeserializeObject<JObject>(userContent);

            if (userData == null)
            {
                return manageableGroups;
            }

            var userId = userData["id"]?.ToString();
            if (string.IsNullOrEmpty(userId))
            {
                return manageableGroups;
            }

            // Fetch user's groups - basic list includes ownerId
            int offset = 0;
            const int limit = 100;

            while (true)
            {
                await RateLimitAsync();
                var groupsResponse = await _httpClient.GetAsync($"users/{userId}/groups?apiKey={ApiKey}&n={limit}&offset={offset}");

                if (!groupsResponse.IsSuccessStatusCode)
                {
                    LoggingService.Debug("API", $"Failed to get user groups: {groupsResponse.StatusCode}");
                    break;
                }

                var groupsContent = await groupsResponse.Content.ReadAsStringAsync();
                var groupsData = JsonConvert.DeserializeObject<List<JObject>>(groupsContent);

                if (groupsData == null || groupsData.Count == 0)
                {
                    break;
                }

                // Process groups - check ownership directly from this response
                foreach (var groupData in groupsData)
                {
                    try
                    {
                        // In users/{userId}/groups response:
                        // - "id" is the membership ID (gmem_*)
                        // - "groupId" is the actual group ID (grp_*)
                        var membershipId = groupData["id"]?.ToString();
                        var groupId = groupData["groupId"]?.ToString(); // This is the actual group ID
                        var groupName = groupData["name"]?.ToString();
                        var ownerId = groupData["ownerId"]?.ToString();

                        // Skip if we've already processed this group or missing group ID
                        if (string.IsNullOrEmpty(groupId) || processedGroupIds.Contains(groupId))
                        {
                            continue;
                        }

                        // Only add groups where user is the owner
                        if (ownerId == userId)
                        {
                            processedGroupIds.Add(groupId); // Mark as processed
                            LoggingService.Info("API", $"✓ {groupName}: User is OWNER");

                            // Parse group info
                            var links = new List<string>();
                            if (groupData["links"] is JArray linkArr)
                            {
                                foreach (var l in linkArr)
                                {
                                    if (l.Type == JTokenType.String)
                                        links.Add(l.ToString());
                                    else if (l.Type == JTokenType.Object)
                                    {
                                        var linkUrl = l["url"]?.ToString() ?? l["linkUrl"]?.ToString();
                                        if (!string.IsNullOrWhiteSpace(linkUrl)) links.Add(linkUrl);
                                    }
                                }
                            }

                            var rules = new List<string>();
                            if (groupData["rules"] is JArray ruleArr)
                            {
                                foreach (var r in ruleArr)
                                {
                                    if (r.Type == JTokenType.String)
                                        rules.Add(r.ToString());
                                    else if (r.Type == JTokenType.Object)
                                    {
                                        var text = r["text"]?.ToString() ?? r["description"]?.ToString();
                                        if (!string.IsNullOrWhiteSpace(text)) rules.Add(text);
                                    }
                                }
                            }

                            var gallery = new List<string>();
                            if (groupData["gallery"] is JArray galArr)
                            {
                                foreach (var g in galArr)
                                {
                                    if (g.Type == JTokenType.String)
                                        gallery.Add(g.ToString());
                                    else if (g.Type == JTokenType.Object)
                                    {
                                        var img = g["imageUrl"]?.ToString() ?? g["url"]?.ToString();
                                        if (!string.IsNullOrWhiteSpace(img)) gallery.Add(img);
                                    }
                                }
                            }

                            var groupInfo = new GroupInfo
                            {
                                Id = groupId, // Use groupId, not membershipId
                                Name = groupData["name"]?.ToString() ?? string.Empty,
                                ShortCode = groupData["shortCode"]?.ToString(),
                                Description = groupData["description"]?.ToString(),
                                MemberCount = groupData["memberCount"]?.Value<int?>() ?? 0,
                                OnlineCount = groupData["onlineMemberCount"]?.Value<int?>() ?? 0,
                                IconUrl = groupData["iconUrl"]?.ToString(),
                                BannerUrl = groupData["bannerUrl"]?.ToString(),
                                Privacy = groupData["privacy"]?.ToString(),
                                OwnerId = groupData["ownerId"]?.ToString(),
                                CreatedAt = groupData["createdAt"]?.Value<DateTime?>(),
                                Links = links,
                                Rules = rules,
                                GalleryImageUrls = gallery
                            };

                            manageableGroups.Add(groupInfo);
                        }
                    }
                    catch (Exception ex)
                    {
                        LoggingService.Error("API", $"Error processing group: {ex.Message}");
                    }
                }

                if (groupsData.Count < limit)
                {
                    break;
                }

                offset += limit;
            }

            LoggingService.Info("API", $"Found {manageableGroups.Count} manageable groups");
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", $"Exception in GetMyManageableGroupsAsync: {ex.Message}");
        }

        return manageableGroups;
    }

    public async Task<UserDetails?> GetUserAsync(string userId)
    {
        try
        {
            LoggingService.Debug("API", $"GetUserAsync — fetching profile for user {userId}");
            await RateLimitAsync();

            var response = await _httpClient.GetAsync($"users/{userId}?apiKey={ApiKey}");

            if (!response.IsSuccessStatusCode)
            {
                LoggingService.Warn("API", $"GetUserAsync failed for {userId} — status: {response.StatusCode}");
                return null;
            }

            var content = await response.Content.ReadAsStringAsync();
            var data = JsonConvert.DeserializeObject<JObject>(content);

            if (data == null)
            {
                LoggingService.Warn("API", $"Failed to parse user response for {userId} — JSON was null or invalid");
                return null;
            }

            LoggingService.Debug("API", $"Parsed user profile: {data["displayName"]} ({userId})");

            var badges = data["badges"]?.ToObject<List<JObject>>() ?? [];
            var badgeNames = badges.Select(b => b["badgeId"]?.ToString() ?? "").ToList();
            var tags = data["tags"]?.ToObject<List<string>>() ?? [];

            // Check for 18+ age verification
            // VRChat uses: ageVerificationStatus = "18+" and ageVerified = true
            var ageVerificationStatus = data["ageVerificationStatus"]?.ToString();
            var ageVerified = data["ageVerified"]?.Value<bool>() ?? false;

            bool isAgeVerified18Plus =
                (ageVerificationStatus == "18+" && ageVerified) ||
                badgeNames.Any(b => b.Contains("age_verification", StringComparison.OrdinalIgnoreCase)) ||
                tags.Any(t => t.Contains("age_verified", StringComparison.OrdinalIgnoreCase));

            LoggingService.Debug("API", $"Age verification for {data["displayName"]}: status={ageVerificationStatus} verified={ageVerified} 18+={isAgeVerified18Plus}");

            // Get profile picture - prefer userIcon, fallback to avatar thumbnail
            var profilePicUrl = data["userIcon"]?.ToString();
            if (string.IsNullOrEmpty(profilePicUrl))
            {
                profilePicUrl = data["currentAvatarThumbnailImageUrl"]?.ToString();
            }

            // Parse last_login date
            DateTime? lastLogin = null;
            var lastLoginStr = data["last_login"]?.ToString();
            if (!string.IsNullOrEmpty(lastLoginStr) && DateTime.TryParse(lastLoginStr, null, System.Globalization.DateTimeStyles.RoundtripKind, out var parsedLogin))
                lastLogin = parsedLogin.ToUniversalTime();

            return new UserDetails
            {
                UserId = data["id"]?.ToString() ?? userId,
                DisplayName = data["displayName"]?.ToString() ?? "Unknown",
                Bio = data["bio"]?.ToString(),
                ProfilePicUrl = profilePicUrl,
                Badges = badgeNames,
                Tags = tags,
                IsAgeVerified = isAgeVerified18Plus,
                LastLogin = lastLogin
            };
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"GetUserAsync exception for user {userId}");
            return null;
        }
    }

    public async Task<List<UserSearchResult>> SearchUsersAsync(string query)
    {
        var results = new List<UserSearchResult>();
        try
        {
            await RateLimitAsync();

            var encodedQuery = Uri.EscapeDataString(query);
            var response = await _httpClient.GetAsync($"users?apiKey={ApiKey}&search={encodedQuery}&n=25");

            if (!response.IsSuccessStatusCode)
            {
                LoggingService.Warn("API", $"User search returned {response.StatusCode} for query '{query}'");
                return results;
            }

            var content = await response.Content.ReadAsStringAsync();
            var users = JsonConvert.DeserializeObject<List<JObject>>(content) ?? [];

            foreach (var user in users)
            {
                // Prefer userIcon over avatar thumbnail
                var profilePic = user["userIcon"]?.ToString();
                if (string.IsNullOrEmpty(profilePic))
                {
                    profilePic = user["currentAvatarThumbnailImageUrl"]?.ToString();
                }

                results.Add(new UserSearchResult
                {
                    UserId = user["id"]?.ToString() ?? "",
                    DisplayName = user["displayName"]?.ToString() ?? "Unknown",
                    ProfilePicUrl = profilePic,
                    StatusDescription = user["statusDescription"]?.ToString()
                });
            }

            LoggingService.Debug("API", $"User search returned {results.Count} result(s) for query '{query}'");
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"SearchUsersAsync exception for query '{query}'");
        }
        return results;
    }

    public async Task<GroupMemberApiResult?> GetGroupMemberAsync(string groupId, string userId)
    {
        try
        {
            await RateLimitAsync();
            var url = $"groups/{groupId}/members/{userId}?apiKey={ApiKey}";
            var response = await _httpClient.GetAsync(url);
            var content = await response.Content.ReadAsStringAsync();
            LogHttp("GROUP_MEMBER", url, response, content);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var data = JsonConvert.DeserializeObject<JObject>(content);

            if (data == null) return null;

            return new GroupMemberApiResult
            {
                UserId = data["userId"]?.ToString() ?? userId,
                DisplayName = data["user"]?["displayName"]?.ToString() ?? "Unknown",
                JoinedAt = data["joinedAt"]?.ToString(),
                RoleIds = data["roleIds"]?.ToObject<List<string>>() ?? [],
                IsRepresenting = data["isRepresenting"]?.Value<bool>() ?? false
            };
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"GetGroupMemberAsync exception for user {userId} in group {groupId}");
            return null;
        }
    }

    public async Task<bool> SendGroupInviteAsync(
        string groupId,
        string userId,
        CancellationToken cancellationToken = default,
        Func<bool>? shouldAbortRateLimitBackoff = null,
        Func<bool>? isInviteQueuePaused = null,
        Action<bool>? onRateLimitWaitingChanged = null)
    {
        try
        {
            var payload = new { userId };

            for (var attempt = 1; attempt <= 3; attempt++)
            {
                await RateLimitAsync();
                var response = await SendJsonAsync(HttpMethod.Post, $"groups/{groupId}/invites", payload);
                var content = await response.Content.ReadAsStringAsync();
                LoggingService.Debug("API", $"SendGroupInvite attempt {attempt}/3 for user {userId} — status: {response.StatusCode}");

                if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                {
                    const int delaySeconds = 60;
                    LoggingService.Warn("API", $"Rate limited (HTTP 429) while inviting user {userId} — waiting {delaySeconds}s before retry (attempt {attempt}/3)");
                    onRateLimitWaitingChanged?.Invoke(true);
                    try
                    {
                        var deadline = DateTime.UtcNow.AddSeconds(delaySeconds);
                        while (DateTime.UtcNow < deadline)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (shouldAbortRateLimitBackoff?.Invoke() == true)
                            {
                                LoggingService.Debug("API", "Rate limit backoff for invite was aborted early — continuing to next invite");
                                break;
                            }

                            while (isInviteQueuePaused?.Invoke() == true && !cancellationToken.IsCancellationRequested)
                                await Task.Delay(100, cancellationToken);

                            if (shouldAbortRateLimitBackoff?.Invoke() == true)
                                break;

                            await Task.Delay(200, cancellationToken);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    finally
                    {
                        onRateLimitWaitingChanged?.Invoke(false);
                    }

                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    LoggingService.Warn("API", $"Group invite failed for user {userId} — status: {response.StatusCode}");
                    return false;
                }

                return true;
            }

            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"SendGroupInviteAsync exception for user {userId}");
            return false;
        }
    }

    public async Task<(bool Success, string? ErrorReason)> SendGroupInviteWithReasonAsync(
        string groupId,
        string userId,
        CancellationToken cancellationToken = default,
        Func<bool>? shouldAbortRateLimitBackoff = null,
        Func<bool>? isInviteQueuePaused = null,
        Action<bool>? onRateLimitWaitingChanged = null)
    {
        try
        {
            var payload = new { userId };

            await RateLimitAsync();
            var response = await SendJsonAsync(HttpMethod.Post, $"groups/{groupId}/invites", payload);
            var content = await response.Content.ReadAsStringAsync();
            LoggingService.Debug("API", $"SendGroupInviteWithReason for user {userId} — status: {response.StatusCode}");

            // HTTP 429 — return immediately so the queue service's rate limiter handles escalation
            if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                return (false, "429");

            if (!response.IsSuccessStatusCode)
            {
                string reason;
                try
                {
                    var errDoc = System.Text.Json.JsonDocument.Parse(content);
                    if (errDoc.RootElement.TryGetProperty("error", out var errObj))
                    {
                        var msg = errObj.TryGetProperty("message", out var m) ? m.GetString() : null;
                        var code = errObj.TryGetProperty("status_code", out var sc) ? sc.GetInt32().ToString() : ((int)response.StatusCode).ToString();
                        reason = $"HTTP {code}: {msg ?? content}";
                    }
                    else
                    {
                        reason = $"HTTP {(int)response.StatusCode}: {content}";
                    }
                }
                catch
                {
                    reason = $"HTTP {(int)response.StatusCode}: {content}";
                }
                LoggingService.Warn("API", $"Group invite with reason failed for user {userId}: {reason}");
                return (false, reason);
            }

            return (true, null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"SendGroupInviteWithReasonAsync exception for user {userId}");
            return (false, $"Exception: {ex.Message}");
        }
    }

    public async Task<List<GroupInviteSent>> GetGroupInvitesSentAsync(string groupId, Action<int, int>? progressCallback = null, List<HttpClient>? burstClients = null)
    {
        var results = new List<GroupInviteSent>();
        try
        {
            if (string.IsNullOrWhiteSpace(groupId)) return results;

            const int limit = 100;
            int currentOffset = 0;
            bool hasMore = true;
            int lastPausedAt = 0;
            const int fetchPauseEvery = 4000;
            const int fetchPauseSeconds = 60;
            
            var clients = (burstClients != null && burstClients.Count > 0) ? burstClients : new List<HttpClient> { _httpClient };

            while (hasMore)
            {
                var tasks = new List<Task>();
                var batchResults = new List<GroupInviteSent>[clients.Count];
                var gotFewerThanLimit = false;

                for (int i = 0; i < clients.Count; i++)
                {
                    if (!hasMore) break;
                    
                    int offset = currentOffset;
                    currentOffset += limit;
                    var client = clients[i];
                    int index = i;

                    tasks.Add(Task.Run(async () =>
                    {
                        int transientFailures = 0;
                        while (true)
                        {
                            await WaitForBurstPacingAsync(client, index);

                            var url = $"groups/{groupId}/invites?apiKey={ApiKey}&n={limit}&offset={offset}";
                            var response = await client.GetAsync(url);

                            if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                            {
                                var retryAfter = response.Headers.RetryAfter?.Delta?.TotalSeconds;
                                var delaySeconds = retryAfter.HasValue ? Math.Max(60, (int)retryAfter.Value) : 60;
                                LoggingService.Warn("API", $"[GetGroupInvitesSent] Rate limited (HTTP 429) for group {groupId}. Waiting {delaySeconds}s.");
                                if (DateTime.Now > _burstRateLimitResetTime)
                                {
                                    _burstRateLimitResetTime = DateTime.Now.AddSeconds(delaySeconds);
                                }
                                await Task.Delay(TimeSpan.FromSeconds(delaySeconds));
                                continue;
                            }

                            if ((int)response.StatusCode >= 500)
                            {
                                transientFailures++;
                                if (transientFailures >= 3) break;
                                await Task.Delay(TimeSpan.FromSeconds(5));
                                continue;
                            }

                            if (!response.IsSuccessStatusCode)
                            {
                                break;
                            }

                            var content = await response.Content.ReadAsStringAsync();
                            var data = JsonConvert.DeserializeObject<List<JObject>>(content) ?? [];
                            
                            if (data.Count == 0)
                            {
                                gotFewerThanLimit = true;
                                break;
                            }

                            var localInvites = new List<GroupInviteSent>();
                            foreach (var item in data)
                            {
                                var userId = item?["userId"]?.ToString();
                                if (string.IsNullOrWhiteSpace(userId)) continue;

                                localInvites.Add(new GroupInviteSent
                                {
                                    UserId = userId,
                                    DisplayName = item?["user"]?["displayName"]?.ToString() ?? string.Empty
                                });
                            }

                            batchResults[index] = localInvites;

                            if (data.Count < limit)
                                gotFewerThanLimit = true;
                                
                            break;
                        }
                    }));
                }

                await Task.WhenAll(tasks);

                foreach (var result in batchResults)
                {
                    if (result != null)
                        results.AddRange(result);
                }

                progressCallback?.Invoke(results.Count, results.Count);

                // Proactive cooldown: pause every 4000 records to avoid hitting VRChat rate limits
                if (!gotFewerThanLimit && results.Count - lastPausedAt >= fetchPauseEvery)
                {
                    await Task.Delay(TimeSpan.FromSeconds(fetchPauseSeconds));
                    lastPausedAt = results.Count;
                }

                if (gotFewerThanLimit)
                    break;
            }
        }
        catch (Exception ex)
        {
            LoggingService.Error("Invites", ex, "GetGroupInvitesSentAsync failed");
        }

        return results;
    }

    public async Task<GroupPostResult?> CreateGroupPostAsync(string groupId, string title, string text, IEnumerable<string>? roleIds = null, string visibility = "public", bool sendNotification = true, string? imageId = null)
    {
        try
        {
            await RateLimitAsync();

            var payload = new Dictionary<string, object?>
            {
                ["title"] = title,
                ["text"] = text,
                ["visibility"] = visibility,
                ["sendNotification"] = sendNotification,
                ["roleIds"] = roleIds?.ToArray()
            };

            if (!string.IsNullOrWhiteSpace(imageId))
            {
                payload["imageId"] = imageId;
            }

            var response = await SendJsonAsync(HttpMethod.Post, $"groups/{groupId}/posts", payload);
            var content = await response.Content.ReadAsStringAsync();
            LoggingService.Debug("API", $"CreateGroupPost response: {response.StatusCode}");
            if (!response.IsSuccessStatusCode)
            {
                LoggingService.Warn("API", $"Group post creation failed — status: {response.StatusCode}");
                return null;
            }

            try
            {
                var json = JsonConvert.DeserializeObject<JObject>(content);
                return new GroupPostResult
                {
                    Id = json?["id"]?.ToString(),
                    Title = json?["title"]?.ToString(),
                    Text = json?["text"]?.ToString(),
                    Visibility = json?["visibility"]?.ToString(),
                    ImageId = json?["imageId"]?.ToString()
                };
            }
            catch (Exception parseEx)
            {
                LoggingService.Error("API", parseEx, "Failed to parse group post creation response");
                return new GroupPostResult();
            }
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, "CreateGroupPostAsync exception");
            return null;
        }
    }

    public async Task<List<GroupRole>> GetGroupRolesAsync(string groupId)
    {
        var roles = new List<GroupRole>();
        try
        {
            await RateLimitAsync();
            var url = $"groups/{groupId}/roles?apiKey={ApiKey}";
            var response = await _httpClient.GetAsync(url);
            var content = await response.Content.ReadAsStringAsync();
            LogHttp("ROLES", url, response, content);
            if (!response.IsSuccessStatusCode)
            {
                return roles;
            }

            var data = JsonConvert.DeserializeObject<List<JObject>>(content);

            if (data != null)
            {
                foreach (var roleData in data)
                {
                    roles.Add(new GroupRole
                    {
                        RoleId = roleData["id"]?.ToString() ?? "",
                        Name = roleData["name"]?.ToString() ?? "Unknown",
                        Description = roleData["description"]?.ToString(),
                        Permissions = roleData["permissions"]?.ToObject<List<string>>() ?? []
                    });
                }
            }
            LoggingService.Debug("API", $"Loaded {roles.Count} role(s) for group {groupId}");
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"GetGroupRolesAsync exception for group {groupId}");
        }
        return roles;
    }

    public async Task<bool> AssignGroupRoleAsync(string groupId, string userId, string roleId)
    {
        try
        {
            await RateLimitAsync();
            var request = new HttpRequestMessage(HttpMethod.Put, $"groups/{groupId}/members/{userId}/roles/{roleId}?apiKey={ApiKey}");
            var response = await _httpClient.SendAsync(request);

            LoggingService.Debug("API", $"AssignGroupRole — user: {userId}, role: {roleId}, status: {response.StatusCode}");
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"AssignGroupRoleAsync exception for user {userId}, role {roleId}");
            return false;
        }
    }

    public async Task<bool> RemoveGroupRoleAsync(string groupId, string userId, string roleId)
    {
        try
        {
            await RateLimitAsync();
            // This endpoint removes a role FROM a user (unassigns the role), NOT deletes the role itself
            var url = $"groups/{groupId}/members/{userId}/roles/{roleId}?apiKey={ApiKey}";
            var request = new HttpRequestMessage(HttpMethod.Delete, url);
            var response = await _httpClient.SendAsync(request);

            var responseBody = await response.Content.ReadAsStringAsync();
            LoggingService.Debug("API", $"RemoveGroupRole — user: {userId}, role: {roleId}, status: {response.StatusCode}");
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"RemoveGroupRoleAsync exception for user {userId}, role {roleId}");
            return false;
        }
    }

    public async Task<GroupRole?> CreateGroupRoleAsync(string groupId, string name, string? description = null)
    {
        try
        {
            await RateLimitAsync();
            var payload = JsonConvert.SerializeObject(new { name, description = description ?? "", permissions = new string[] { } });
            var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var resp = await _httpClient.PostAsync($"groups/{groupId}/roles?apiKey={ApiKey}", content);
            var raw = await resp.Content.ReadAsStringAsync();
            LoggingService.Debug("API", $"CreateGroupRole '{name}' for {groupId}: {resp.StatusCode}");
            if (!resp.IsSuccessStatusCode) return null;
            var data = JsonConvert.DeserializeObject<JObject>(raw);
            return data == null ? null : new GroupRole
            {
                RoleId = data["id"]?.ToString() ?? "",
                Name = data["name"]?.ToString() ?? name,
                Description = data["description"]?.ToString()
            };
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"CreateGroupRole failed for group {groupId}");
            return null;
        }
    }

    public async Task<bool> JoinGroupAsync(string groupId)
    {
        try
        {
            await RateLimitAsync();
            var content = new StringContent("{}", Encoding.UTF8, "application/json");
            var resp = await _httpClient.PostAsync($"groups/{groupId}/join?apiKey={ApiKey}", content);
            LoggingService.Debug("API", $"JoinGroup {groupId}: {resp.StatusCode}");
            return resp.IsSuccessStatusCode || resp.StatusCode == System.Net.HttpStatusCode.Accepted;
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"JoinGroupAsync failed for {groupId}");
            return false;
        }
    }

    public async Task<List<string>> GetGroupMemberRolesAsync(string groupId, string userId)
    {
        try
        {
            var member = await GetGroupMemberAsync(groupId, userId);
            return member?.RoleIds ?? [];
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"GetGroupMemberRolesAsync exception for user {userId} in group {groupId}");
            return [];
        }
    }

    public async Task<bool> RemoveGroupMemberRoleAsync(string groupId, string userId, string roleId)
    {
        // Alias to RemoveGroupRoleAsync for clarity in security context
        return await RemoveGroupRoleAsync(groupId, userId, roleId);
    }

    public async Task<bool> KickGroupMemberAsync(string groupId, string userId, string? reason = null, string? description = null)
    {
        try
        {
            await RateLimitAsync();
            var request = new HttpRequestMessage(HttpMethod.Delete, $"groups/{groupId}/members/{userId}?apiKey={ApiKey}");
            var response = await _httpClient.SendAsync(request);

            LoggingService.Debug("API", $"KickGroupMember — user: {userId}, status: {response.StatusCode}");

            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"KickGroupMemberAsync exception for user {userId}");
            return false;
        }
    }

    public async Task<bool> BanGroupMemberAsync(string groupId, string userId, string? reason = null, string? description = null)
    {
        try
        {
            await RateLimitAsync();
            var payload = JsonConvert.SerializeObject(new { userId });
            var request = new HttpRequestMessage(HttpMethod.Post, $"groups/{groupId}/bans?apiKey={ApiKey}")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            var response = await _httpClient.SendAsync(request);

            LoggingService.Debug("API", $"BanGroupMember — user: {userId}, status: {response.StatusCode}");

            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"BanGroupMemberAsync exception for user {userId}");
            return false;
        }
    }

    public Task<bool> WarnUserAsync(string groupId, string userId, string reason, string? description = null)
    {
        LoggingService.Info("API", $"WarnUser called for {userId} — reason: {reason} (stub only, no API call made)");
        return Task.FromResult(true);
    }

    public async Task<bool> UnbanGroupMemberAsync(string groupId, string userId)
    {
        try
        {
            await RateLimitAsync();
            var request = new HttpRequestMessage(HttpMethod.Delete, $"groups/{groupId}/bans/{userId}?apiKey={ApiKey}");
            var response = await _httpClient.SendAsync(request);

            LoggingService.Debug("API", $"UnbanGroupMember — user: {userId}, status: {response.StatusCode}");
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"UnbanGroupMemberAsync exception for user {userId}");
            return false;
        }
    }

    public async Task<JsonElement?> GetGroupAuditLogsAsync(string groupId, int count = 100, int offset = 0)
    {
        try
        {
            LoggingService.Debug("AUDIT-API", $"Fetching audit logs for group {groupId} — count: {count}, offset: {offset}");

            await RateLimitAsync();
            var url = $"groups/{groupId}/auditLogs?apiKey={ApiKey}&n={count}&offset={offset}";

            var response = await _httpClient.GetAsync(url);
            LoggingService.Debug("AUDIT-API", $"Audit log fetch status: {response.StatusCode}");

            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync();
                LoggingService.Warn("AUDIT-API", $"Audit log fetch failed for group {groupId} — status: {response.StatusCode}");
                return null;
            }

            var content = await response.Content.ReadAsStringAsync();
            var json = System.Text.Json.JsonSerializer.Deserialize<JsonElement>(content);

            if (json.TryGetProperty("results", out var results))
            {
                var resultArray = results.EnumerateArray().ToList();
                LoggingService.Debug("AUDIT-API", $"Audit log fetch returned {resultArray.Count} result(s) for group {groupId}");
            }

            return json;
        }
        catch (Exception ex)
        {
            LoggingService.Error("AUDIT-API", ex, $"Exception while fetching audit logs for group {groupId}");
            return null;
        }
    }

    public async Task<string?> UploadImageAsync(string filePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                LoggingService.Warn("API", $"Image upload failed — file not found: {filePath}");
                return null;
            }

            var bytes = await File.ReadAllBytesAsync(filePath);
            var mime = GetMimeType(filePath);
            var endpoints = new[] { "images", "image" }; // try both in case VRChat expects singular/plural

            foreach (var endpoint in endpoints)
            {
                try
                {
                    await RateLimitAsync();
                    using var content = new MultipartFormDataContent();
                    var fileContent = new ByteArrayContent(bytes);
                    fileContent.Headers.ContentType = new MediaTypeHeaderValue(mime);
                    content.Add(fileContent, "file", Path.GetFileName(filePath));

                    var response = await _httpClient.PostAsync($"{endpoint}?apiKey={ApiKey}", content);
                    var respText = await response.Content.ReadAsStringAsync();
                    LoggingService.Debug("API", $"Image upload via '{endpoint}' — status: {response.StatusCode}");
                    if (!response.IsSuccessStatusCode)
                    {
                        LoggingService.Warn("API", $"Image upload via '{endpoint}' failed — status: {response.StatusCode}");
                        continue;
                    }

                    var obj = JsonConvert.DeserializeObject<JObject>(respText);
                    var imageId = obj?["id"]?.ToString() ?? obj?["imageId"]?.ToString() ?? obj?["file"]?["id"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(imageId))
                    {
                        LoggingService.Debug("API", $"Image uploaded successfully — imageId: {imageId}");
                        return imageId;
                    }
                }
                catch (Exception inner)
                {
                    LoggingService.Warn("API", $"Image upload via '{endpoint}' threw an exception: {inner.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, "UploadImageAsync exception");
        }

        return null;
    }

    public async Task<GroupCalendarEvent?> CreateGroupEventAsync(string groupId, GroupEventCreateRequest request)
    {
        try
        {
            var url = $"calendar/{groupId}/event?apiKey={ApiKey}";
            var response = await SendJsonAsync(HttpMethod.Post, url, request);
            var content = await response.Content.ReadAsStringAsync();
            LoggingService.Debug("API", $"CreateGroupEvent response: {response.StatusCode}");
            if (!response.IsSuccessStatusCode)
            {
                LoggingService.Warn("API", $"Group event creation failed — status: {response.StatusCode}");
                throw new InvalidOperationException($"VRChat create failed ({response.StatusCode}): {content}");
            }
            return System.Text.Json.JsonSerializer.Deserialize<GroupCalendarEvent>(content, _jsonOptions);
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, "CreateGroupEventAsync exception");
            return null;
        }
    }

    public async Task<bool> DeleteGroupEventAsync(string groupId, string eventId)
    {
        try
        {
            var url = $"calendar/{groupId}/event/{eventId}?apiKey={ApiKey}";
            var response = await SendJsonAsync(HttpMethod.Delete, url, null);
            var content = await response.Content.ReadAsStringAsync();
            LoggingService.Debug("API", $"DeleteGroupEvent response: {response.StatusCode}");
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                LoggingService.Debug("API", "Event already missing on VRChat — trying alternate delete endpoint");
                var altUrl = $"calendar/event/{eventId}?apiKey={ApiKey}";
                var altResp = await SendJsonAsync(HttpMethod.Delete, altUrl, null);
                var altContent = await altResp.Content.ReadAsStringAsync();
                LoggingService.Debug("API", $"Alternate event delete status: {altResp.StatusCode}");
                if (altResp.StatusCode == HttpStatusCode.NotFound)
                {
                    LoggingService.Debug("API", "Alternate endpoint also reports missing — treating event as already deleted");
                    return true;
                }
                if (!altResp.IsSuccessStatusCode)
                {
                    LoggingService.Warn("API", $"Alternate event delete failed — status: {altResp.StatusCode}");
                    return false;
                }
                return true;
            }
            if (!response.IsSuccessStatusCode)
            {
                LoggingService.Warn("API", $"Group event delete failed — status: {response.StatusCode}");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"DeleteGroupEventAsync exception for event {eventId}");
            return false;
        }
    }

    public async Task<List<GroupPost>> GetGroupPostsAsync(string groupId, int n = 60, int offset = 0, bool publicOnly = false)
    {
        var posts = new List<GroupPost>();
        try
        {
            await RateLimitAsync();
            var url = $"groups/{groupId}/posts?apiKey={ApiKey}&n={n}&offset={offset}&publicOnly={publicOnly.ToString().ToLower()}";
            var response = await _httpClient.GetAsync(url);
            var content = await response.Content.ReadAsStringAsync();
            LogHttp("GROUP-POSTS", url, response, content);
            if (!response.IsSuccessStatusCode)
            {
                return posts;
            }

            var json = JObject.Parse(content);
            if (json["posts"] is not JArray postsArray)
            {
                return posts;
            }

            foreach (var p in postsArray)
            {
                var post = new GroupPost
                {
                    Id = p["id"]?.ToString() ?? string.Empty,
                    GroupId = p["groupId"]?.ToString() ?? string.Empty,
                    AuthorId = p["authorId"]?.ToString() ?? string.Empty,
                    EditorId = p["editorId"]?.ToString(),
                    Visibility = p["visibility"]?.ToString() ?? "public",
                    Title = p["title"]?.ToString() ?? string.Empty,
                    Text = p["text"]?.ToString() ?? string.Empty,
                    ImageId = p["imageId"]?.ToString(),
                    ImageUrl = p["imageUrl"]?.ToString()
                };

                if (p["roleId"] is JArray rolesArr)
                {
                    post.RoleIds = [.. rolesArr.Select(r => r.ToString())];
                }

                if (DateTime.TryParse(p["createdAt"]?.ToString(), out var created))
                {
                    post.CreatedAt = created;
                }
                if (DateTime.TryParse(p["updatedAt"]?.ToString(), out var updated))
                {
                    post.UpdatedAt = updated;
                }

                posts.Add(post);
            }
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"GetGroupPostsAsync exception for group {groupId}");
        }
        return posts;
    }

    public async Task<bool> DeleteGroupPostAsync(string groupId, string postId)
    {
        try
        {
            await RateLimitAsync();
            var url = $"groups/{groupId}/posts/{postId}?apiKey={ApiKey}";
            var request = new HttpRequestMessage(HttpMethod.Delete, url);
            var response = await _httpClient.SendAsync(request);
            var content = await response.Content.ReadAsStringAsync();
            LogHttp("GROUP-POST-DELETE", url, response, content);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"DeleteGroupPostAsync exception for post {postId}");
            return false;
        }
    }

    public async Task<GroupPost?> UpdateGroupPostAsync(string groupId, string postId, string title, string text, string visibility = "public", bool sendNotification = false)
    {
        try
        {
            var payload = new Dictionary<string, object>
            {
                ["title"] = title,
                ["text"] = text,
                ["visibility"] = visibility,
                ["sendNotification"] = sendNotification
            };

            var response = await SendJsonAsync(HttpMethod.Put, $"groups/{groupId}/posts/{postId}", payload);
            var content = await response.Content.ReadAsStringAsync();
            LoggingService.Debug("API", $"UpdateGroupPost response: {response.StatusCode}");
            if (!response.IsSuccessStatusCode)
            {
                LoggingService.Warn("API", $"Group post update failed — status: {response.StatusCode}");
                return null;
            }

            var json = JObject.Parse(content);
            return new GroupPost
            {
                Id = json["id"]?.ToString() ?? string.Empty,
                GroupId = json["groupId"]?.ToString() ?? string.Empty,
                AuthorId = json["authorId"]?.ToString() ?? string.Empty,
                EditorId = json["editorId"]?.ToString(),
                Visibility = json["visibility"]?.ToString() ?? "public",
                Title = json["title"]?.ToString() ?? string.Empty,
                Text = json["text"]?.ToString() ?? string.Empty,
                ImageId = json["imageId"]?.ToString(),
                ImageUrl = json["imageUrl"]?.ToString(),
                CreatedAt = DateTime.TryParse(json["createdAt"]?.ToString(), out var created) ? created : DateTime.UtcNow,
                UpdatedAt = DateTime.TryParse(json["updatedAt"]?.ToString(), out var updated) ? updated : null
            };
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"UpdateGroupPostAsync exception for post {postId}");
            return null;
        }
    }

    public async Task<List<GroupCalendarEvent>> GetGroupEventsAsync(string groupId)
    {
        var results = new List<GroupCalendarEvent>();
        const int pageSize = 100;
        var offset = 0;
        var date = DateTime.UtcNow.ToString("o");

        try
        {
            while (true)
            {
                var url = $"calendar/{groupId}?apiKey={ApiKey}&n={pageSize}&offset={offset}&date={Uri.EscapeDataString(date)}";
                var response = await SendJsonAsync(HttpMethod.Get, url, null);
                var content = await response.Content.ReadAsStringAsync();
                LogHttp("EVENT-API", url, response, content, $"offset={offset}");
                if (!response.IsSuccessStatusCode)
                {
                    break;
                }

                // VRChat may return either a bare array or a wrapped object with "results" and "hasNext".
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(content);
                    if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array)
                    {
                        var parsedList = System.Text.Json.JsonSerializer.Deserialize<List<GroupCalendarEvent>>(content, _jsonOptions) ?? [];
                        results.AddRange(parsedList);
                        if (parsedList.Count < pageSize)
                        {
                            break;
                        }
                        offset += pageSize;
                        continue;
                    }

                    if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object)
                    {
                        var parsedWrapped = System.Text.Json.JsonSerializer.Deserialize<GroupEventListResponse>(content, _jsonOptions);
                        if (parsedWrapped != null)
                        {
                            results.AddRange(parsedWrapped.Results ?? []);
                            if (!parsedWrapped.HasNext || (parsedWrapped.Results?.Count ?? 0) < pageSize)
                            {
                                break;
                            }
                            offset += pageSize;
                            continue;
                        }
                    }
                }
                catch (Exception parseEx)
                {
                    LoggingService.Error("API", parseEx, "Failed to parse group events list response");
                }

                LoggingService.Warn("API", "Group events response was an unexpected shape — stopping pagination");
                break;
            }
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"GetGroupEventsAsync exception for group {groupId}");
        }

        return results;
    }

    public async Task<WorldInfo?> GetWorldAsync(string worldId)
    {
        try
        {
            await RateLimitAsync();
            var response = await _httpClient.GetAsync($"worlds/{worldId}?apiKey={ApiKey}");
            var content = await response.Content.ReadAsStringAsync();
            LoggingService.Debug("API", $"GetWorld response: {response.StatusCode}");
            if (!response.IsSuccessStatusCode)
            {
                LoggingService.Warn("API", $"GetWorldAsync failed for {worldId} — status: {response.StatusCode}");
                return null;
            }
            return JsonConvert.DeserializeObject<WorldInfo>(content);
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"GetWorldAsync exception for world {worldId}");
            return null;
        }
    }

    public async Task<List<WorldInfo>> SearchWorldsAsync(string query, int n = 20, int offset = 0, string sort = "relevance")
    {
        var results = new List<WorldInfo>();
        try
        {
            await RateLimitAsync();
            var url = $"worlds?apiKey={ApiKey}&n={n}&offset={offset}&sort={sort}&search={Uri.EscapeDataString(query ?? string.Empty)}&tag=system_approved";
            var response = await _httpClient.GetAsync(url);
            var content = await response.Content.ReadAsStringAsync();
            LoggingService.Debug("API", $"SearchWorlds response: {response.StatusCode}");
            if (!response.IsSuccessStatusCode)
            {
                LoggingService.Warn("API", $"World search failed for query '{query}' — status: {response.StatusCode}");
                return results;
            }
            var parsed = JsonConvert.DeserializeObject<List<WorldInfo>>(content);
            if (parsed != null) results = parsed;
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"SearchWorldsAsync exception for query '{query}'");
        }
        return results;
    }

    public async Task<bool> SelfInviteAsync(string worldId, string instanceId, string? shortName = null, string? userId = null)
    {
        try
        {
            await RateLimitAsync();

            // VRCX posts the raw worldId:instanceId path; keep it unencoded and pass shortName as a query param only.
            var url = $"invite/myself/to/{worldId}:{instanceId}";
            if (!string.IsNullOrWhiteSpace(shortName))
            {
                url += $"?shortName={Uri.EscapeDataString(shortName)}";
            }

            var response = await _httpClient.PostAsync(url, null);
            var content = await response.Content.ReadAsStringAsync();
            LoggingService.Debug("API", $"SelfInvite response: {response.StatusCode}");
            if (!response.IsSuccessStatusCode)
            {
                LoggingService.Warn("API", $"SelfInviteAsync failed — status: {response.StatusCode}");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, "SelfInviteAsync exception");
            return false;
        }
    }

    public async Task<InstanceCreateResult?> CreateInstanceAsync(
        string worldId,
        string region,
        string groupId,
        string groupAccessType,
        bool ageGate,
        bool queueEnabled,
        string? displayName = null,
        string? shortName = null,
        bool canRequestInvite = false,
        IEnumerable<string>? roleIds = null,
        string type = "group")
    {
        try
        {
            await RateLimitAsync();

            // Mirror VRCX: let the API build the instanceId; send only the access/ownership fields.
            var payload = new Dictionary<string, object?>
            {
                ["worldId"] = worldId,
                ["type"] = type,
                ["region"] = region,
                ["ownerId"] = groupId,
                ["groupAccessType"] = groupAccessType,
                ["queueEnabled"] = queueEnabled
            };

            if (ageGate)
            {
                payload["ageGate"] = true;
            }
            if (!string.IsNullOrWhiteSpace(displayName))
            {
                payload["displayName"] = displayName;
            }
            if (!string.IsNullOrWhiteSpace(shortName))
            {
                payload["shortName"] = shortName;
            }
            if (canRequestInvite)
            {
                payload["canRequestInvite"] = true;
            }
            if (roleIds != null && roleIds.Any())
            {
                payload["roleIds"] = roleIds.ToArray();
            }

            var response = await SendJsonAsync(HttpMethod.Post, "instances", payload);
            var content = await response.Content.ReadAsStringAsync();
            LoggingService.Debug("API", $"CreateInstance response: {response.StatusCode}");
            if (!response.IsSuccessStatusCode)
            {
                LoggingService.Warn("API", $"Instance creation failed — status: {response.StatusCode}");
                return null;
            }

            try
            {
                var json = JsonConvert.DeserializeObject<JObject>(content);
                return new InstanceCreateResult
                {
                    Location = json?["location"]?.ToString(),
                    WorldId = json?["worldId"]?.ToString(),
                    InstanceId = json?["instanceId"]?.ToString(),
                    ShortName = json?["shortName"]?.ToString(),
                    SecureName = json?["secureName"]?.ToString(),
                    DisplayName = json?["displayName"]?.ToString()
                };
            }
            catch (Exception parseEx)
            {
                LoggingService.Error("API", parseEx, "Failed to parse instance creation response");
                return new InstanceCreateResult();
            }
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, "CreateInstanceAsync exception");
            return null;
        }
    }

    public async Task<LoginResult> RestoreSessionAsync(string authCookie, string? twoFactorCookie,
        string? username = null, string? password = null)
    {
        try
        {
            LoggingService.Info("API", "Attempting to restore session from cached cookies");

            // Load cookies into the container
            var baseUri = new Uri(BaseUrl);
            _cookieContainer.Add(baseUri, new Cookie("auth", authCookie, "/", ".vrchat.cloud"));
            if (!string.IsNullOrEmpty(twoFactorCookie))
            {
                _cookieContainer.Add(baseUri, new Cookie("twoFactorAuth", twoFactorCookie, "/", ".vrchat.cloud"));
            }

            _authToken = authCookie;
            _twoFactorToken = twoFactorCookie;

            // --- Step 1: Try restoring with the stored cookie ---
            await RateLimitAsync();
            var response = await _httpClient.GetAsync($"auth/user?apiKey={ApiKey}&mac={GetMacAddress()}");
            var content = await response.Content.ReadAsStringAsync();

            LoggingService.Debug("API", $"Session restore response: {response.StatusCode}");

            if (response.IsSuccessStatusCode)
            {
                var data = JsonConvert.DeserializeObject<JObject>(content);

                // Check if 2FA is still required (session partially valid but IP changed)
                if (data?["requiresTwoFactorAuth"] != null)
                {
                    LoggingService.Debug("API", "Auth cookie valid but 2FA re-challenge detected — will attempt silent re-login with kept 2FA token");
                    // Fall through to Step 2 below
                }
                else
                {
                    // Fully valid session
                    CurrentUserId = data?["id"]?.ToString();
                    CurrentUserDisplayName = data?["displayName"]?.ToString();
                    CurrentUserProfilePicUrl = data?["userIcon"]?.ToString();
                    if (string.IsNullOrEmpty(CurrentUserProfilePicUrl))
                    {
                        CurrentUserProfilePicUrl = data?["currentAvatarThumbnailImageUrl"]?.ToString()
                            ?? data?["currentAvatarImageUrl"]?.ToString();
                    }
                    IsLoggedIn = true;
                    LoggingService.Success("API", $"Session restored for: {CurrentUserDisplayName}");
                    return new LoginResult
                    {
                        Success = true,
                        UserId = CurrentUserId,
                        DisplayName = CurrentUserDisplayName,
                        Message = "Session restored"
                    };
                }
            }
            else
            {
                LoggingService.Warn("API", "Session restore failed — auth cookie has expired (possibly due to IP change)");
            }

            // --- Step 2: Cookie expired or 2FA re-prompt — silently re-login keeping the 2FA cookie ---
            if (!string.IsNullOrEmpty(username) && !string.IsNullOrEmpty(password))
            {
                LoggingService.Info("API", $"Attempting silent re-login for {username} (keeping 2FA cookie)");
                var reloginResult = await LoginAsync(username, password, keep2FACookie: true);
                if (reloginResult.Success)
                {
                    LoggingService.Success("API", "Silent re-login succeeded — session fully restored");
                    return reloginResult;
                }
                LoggingService.Warn("API", $"Silent re-login failed: {reloginResult.Message}");
            }

            LoggingService.Warn("API", "Session restore fully failed — user will need to log in again");
            ClearAuthenticationState();
            return new LoginResult
            {
                Success = false,
                Message = "Session expired"
            };
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, "RestoreSessionAsync threw an unexpected exception");
            ClearAuthenticationState();
            return new LoginResult
            {
                Success = false,
                Message = $"Session restore failed: {ex.Message}"
            };
        }
    }

    public string? GetAuthCookie()
    {
        try
        {
            var cookies = _cookieContainer.GetCookies(new Uri(BaseUrl));
            foreach (Cookie cookie in cookies)
            {
                if (cookie.Name == "auth")
                    return cookie.Value;
            }
        }
        catch { }
        return _authToken;
    }

    public string? GetTwoFactorCookie()
    {
        try
        {
            var cookies = _cookieContainer.GetCookies(new Uri(BaseUrl));
            foreach (Cookie cookie in cookies)
            {
                if (cookie.Name == "twoFactorAuth")
                    return cookie.Value;
            }
        }
        catch { }
        return _twoFactorToken;
    }

    public void ClearAuthenticationState()
    {
        var preservedGroup = CurrentGroupId;
        IsLoggedIn = false;
        CurrentUserId = null;
        CurrentUserDisplayName = null;
        CurrentUserProfilePicUrl = null;
        CurrentGroupId = preservedGroup;
        _authToken = null;
        _twoFactorToken = null;
        _cookieContainer.GetCookies(new Uri(BaseUrl)).Cast<Cookie>().ToList().ForEach(c => c.Expired = true);
    }

    public void PrepareForAccountSwitch() => ClearAuthenticationState();

    public void Logout()
    {
        ClearAuthenticationState();
        CurrentGroupId = null;
    }

    public async Task<bool> IsRateLimitedAsync()
    {
        try
        {
            var resp = await _httpClient.GetAsync($"auth/user?apiKey={ApiKey}");
            return resp.StatusCode == System.Net.HttpStatusCode.TooManyRequests;
        }
        catch
        {
            return false;
        }
    }

    public async Task<List<FriendInfo>> GetFriendsAsync(bool onlineOnly = false, int n = 100, int offset = 0)
    {
        var friends = new List<FriendInfo>();
        try
        {
            await RateLimitAsync();

            var url = onlineOnly
                ? $"auth/user/friends?apiKey={ApiKey}&offline=false&n={n}&offset={offset}"
                : $"auth/user/friends?apiKey={ApiKey}&n={n}&offset={offset}";

            var response = await _httpClient.GetAsync(url);

            if (!response.IsSuccessStatusCode)
            {
                LoggingService.Warn("API", $"GetFriendsAsync failed — status: {response.StatusCode}");
                return friends;
            }

            var content = await response.Content.ReadAsStringAsync();
            var users = JsonConvert.DeserializeObject<List<JObject>>(content) ?? [];

            foreach (var user in users)
            {
                var profilePic = user["userIcon"]?.ToString();
                if (string.IsNullOrEmpty(profilePic))
                {
                    profilePic = user["currentAvatarThumbnailImageUrl"]?.ToString();
                }

                var tags = user["tags"]?.ToObject<List<string>>() ?? [];
                var isAgeVerified = tags.Contains("system_age_verified") || tags.Contains("system_age_verification_approved");

                friends.Add(new FriendInfo
                {
                    UserId = user["id"]?.ToString() ?? string.Empty,
                    DisplayName = user["displayName"]?.ToString() ?? string.Empty,
                    ProfilePicUrl = profilePic,
                    StatusDescription = user["statusDescription"]?.ToString(),
                    Status = user["status"]?.ToString() ?? "offline",
                    Location = user["location"]?.ToString() ?? string.Empty,
                    IsAgeVerified = isAgeVerified,
                    Tags = tags
                });
            }

            LoggingService.Debug("API", $"Retrieved {friends.Count} friend(s)");
            return friends;
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, "GetFriendsAsync exception");
            return friends;
        }
    }

    public async Task<InstanceDetails?> GetInstanceAsync(string worldId, string instanceId)
    {
        try
        {
            await RateLimitAsync();

            var url = $"instances/{worldId}:{instanceId}?apiKey={ApiKey}";
            var response = await _httpClient.GetAsync(url);

            if (!response.IsSuccessStatusCode)
            {
                LoggingService.Warn("API", $"GetInstanceAsync failed for {worldId}:{instanceId} — status: {response.StatusCode}");
                return null;
            }

            var content = await response.Content.ReadAsStringAsync();
            var data = JsonConvert.DeserializeObject<JObject>(content);

            if (data == null)
                return null;

            return new InstanceDetails
            {
                InstanceId = data["id"]?.ToString() ?? string.Empty,
                WorldId = data["worldId"]?.ToString() ?? string.Empty,
                Name = data["name"]?.ToString() ?? string.Empty,
                Region = data["region"]?.ToString() ?? string.Empty,
                Capacity = data["capacity"]?.Value<int>() ?? 0,
                UserCount = data["n_users"]?.Value<int>() ?? 0,
                OwnerId = data["ownerId"]?.ToString(),
                Tags = data["tags"]?.ToObject<List<string>>() ?? []
            };
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"GetInstanceAsync exception for {worldId}:{instanceId}");
            return null;
        }
    }

    public async Task<bool> InviteUserToInstanceAsync(string userId, string worldId, string instanceId)
    {
        try
        {
            await RateLimitAsync();

            var payload = new
            {
                instanceId = $"{worldId}:{instanceId}"
            };

            var request = new HttpRequestMessage(HttpMethod.Post, $"invite/{userId}?apiKey={ApiKey}")
            {
                Content = new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json")
            };

            var response = await _httpClient.SendAsync(request);
            var content = await response.Content.ReadAsStringAsync();

            LoggingService.Debug("API", $"InviteUserToInstance response: {response.StatusCode}");

            if (!response.IsSuccessStatusCode)
            {
                LoggingService.Warn("API", $"Invite to instance failed for user {userId} — status: {response.StatusCode}");
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"InviteUserToInstanceAsync exception for user {userId}");
            return false;
        }
    }

    public async Task<List<GroupJoinRequest>> GetGroupJoinRequestsAsync(string groupId)
    {
        try
        {
            await RateLimitAsync();
            var url = $"groups/{groupId}/requests?apiKey={ApiKey}";
            var response = await _httpClient.GetAsync(url);
            var content = await response.Content.ReadAsStringAsync();

            LogHttp("GROUP-REQUESTS", url, response, content);

            if (!response.IsSuccessStatusCode)
            {
                LoggingService.Warn("API", $"GetGroupJoinRequestsAsync failed for group {groupId} — status: {response.StatusCode}");
                return [];
            }

            var json = JsonConvert.DeserializeObject<JArray>(content);
            if (json == null)
            {
                return [];
            }

            var requests = new List<GroupJoinRequest>();
            foreach (var item in json)
            {
                if (item["user"] is not JObject userObj) continue;

                var tags = userObj["tags"]?.ToObject<List<string>>() ?? [];
                var isAgeVerified = tags.Any(t => t.Contains("system_age_verified") || t.Contains("age_verified"));

                requests.Add(new GroupJoinRequest
                {
                    UserId = userObj["id"]?.ToString() ?? "",
                    DisplayName = userObj["displayName"]?.ToString() ?? "",
                    ProfilePicUrl = userObj["currentAvatarImageUrl"]?.ToString() ?? userObj["profilePicOverride"]?.ToString(),
                    CreatedAt = item["createdAt"]?.ToString(),
                    IsAgeVerified = isAgeVerified,
                    Tags = tags
                });
            }

            return requests;
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"GetGroupJoinRequestsAsync exception for group {groupId}");
            return [];
        }
    }

    public async Task<bool> RespondToGroupJoinRequestAsync(string groupId, string userId, string action)
    {
        try
        {
            await RateLimitAsync();

            var payload = new
            {
                action // "accept" or "reject"
            };

            var url = $"groups/{groupId}/requests/{userId}?apiKey={ApiKey}";
            var request = new HttpRequestMessage(HttpMethod.Put, url)
            {
                Content = new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json")
            };

            var response = await _httpClient.SendAsync(request);
            var content = await response.Content.ReadAsStringAsync();
            LogHttp("GROUP-REQUEST-RESPOND", url, response, content);

            if (!response.IsSuccessStatusCode)
            {
                LoggingService.Warn("API", $"Failed to {action} join request for user {userId} — status: {response.StatusCode}");
                return false;
            }

            LoggingService.Debug("API", $"Join request for user {userId} successfully {action}ed");
            return true;
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"RespondToGroupJoinRequestAsync exception for user {userId}, action '{action}'");
            return false;
        }
    }

    public async Task<List<GroupInstanceDetails>> GetGroupInstancesAsync(string groupId)
    {
        var instances = new List<GroupInstanceDetails>();

        try
        {
            await RateLimitAsync();

            var url = $"groups/{groupId}/instances?apiKey={ApiKey}";
            LoggingService.Debug("API", $"Fetching instances for group: {groupId}");

            var response = await _httpClient.GetAsync(url);
            var content = await response.Content.ReadAsStringAsync();
            LogHttp("GROUP-INSTANCES", url, response, content);

            if (!response.IsSuccessStatusCode)
            {
                LoggingService.Warn("API", $"GetGroupInstancesAsync failed for group {groupId} — status: {response.StatusCode}");
                return instances;
            }

            var json = JArray.Parse(content);

            foreach (var item in json)
            {
                try
                {
                    var instance = new GroupInstanceDetails
                    {
                        InstanceId = item["instanceId"]?.ToString() ?? item["id"]?.ToString() ?? "",
                        WorldId = item["worldId"]?.ToString() ?? item["location"]?.ToString()?.Split(':').FirstOrDefault() ?? "",
                        Region = item["region"]?.ToString() ?? "unknown",
                        UserCount = item["userCount"]?.Value<int>() ?? item["n_users"]?.Value<int>() ?? 0,
                        OwnerId = item["ownerId"]?.ToString() ?? "",
                        QueueEnabled = item["queueEnabled"]?.Value<bool>() ?? false
                    };

                    // Try to get age gate info
                    if (item["ageGate"] != null)
                    {
                        instance.AgeGated = item["ageGate"]!.Value<bool>();
                    }
                    else if (item["ageVerified"] != null)
                    {
                        instance.AgeGated = item["ageVerified"]!.Value<bool>();
                    }

                    // Try to get world name from nested world object or separate field
                    if (item["world"] != null)
                    {
                        instance.WorldName = item["world"]!["name"]?.ToString() ?? "";
                    }
                    else if (item["worldName"] != null)
                    {
                        instance.WorldName = item["worldName"]!.ToString();
                    }

                    // Try to get owner name
                    if (item["owner"] != null)
                    {
                        instance.OwnerName = item["owner"]!["displayName"]?.ToString() ?? "";
                    }
                    else if (item["ownerDisplayName"] != null)
                    {
                        instance.OwnerName = item["ownerDisplayName"]!.ToString();
                    }

                    // Try to get creation time
                    if (item["createdAt"] != null || item["created_at"] != null)
                    {
                        var createdAtStr = item["createdAt"]?.ToString() ?? item["created_at"]?.ToString();
                        if (DateTime.TryParse(createdAtStr, out var createdAt))
                        {
                            instance.CreatedAt = createdAt;
                        }
                    }

                    // Get access type
                    instance.AccessType = item["groupAccessType"]?.ToString() ?? item["accessType"]?.ToString();

                    instances.Add(instance);
                }
                catch (Exception parseEx)
                {
                    LoggingService.Warn("API", $"Failed to parse instance entry: {parseEx.Message}");
                }
            }

            LoggingService.Debug("API", $"Found {instances.Count} active instance(s) for group {groupId}");
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"GetGroupInstancesAsync exception for group {groupId}");
        }

        return instances;
    }

    public async Task<bool> DeleteGroupInstanceAsync(string groupId, string instanceId)
    {
        try
        {
            await RateLimitAsync();

            var url = $"groups/{groupId}/instances/{instanceId}?apiKey={ApiKey}";
            LoggingService.Debug("API", $"Deleting instance {instanceId} from group {groupId}");

            var request = new HttpRequestMessage(HttpMethod.Delete, url);
            var response = await _httpClient.SendAsync(request);
            var content = await response.Content.ReadAsStringAsync();
            LogHttp("GROUP-INSTANCE-DELETE", url, response, content);

            if (!response.IsSuccessStatusCode)
            {
                LoggingService.Warn("API", $"Instance delete failed for {instanceId} — status: {response.StatusCode}");
                return false;
            }

            LoggingService.Debug("API", $"Instance {instanceId} deleted successfully");
            return true;
        }
        catch (Exception ex)
        {
            LoggingService.Error("API", ex, $"DeleteGroupInstanceAsync exception for instance {instanceId}");
            return false;
        }
    }
}

public class LoginResult
{
    public bool Success { get; set; }
    public bool Requires2FA { get; set; }
    public List<string> TwoFactorTypes { get; set; } = [];
    public string? UserId { get; set; }
    public string? DisplayName { get; set; }
    public string? Message { get; set; }
}

public class GroupMember
{
    public string UserId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? JoinedAt { get; set; }
    public List<string> RoleIds { get; set; } = [];
    public bool? IsAgeVerified { get; set; }

    public string RoleSummary => RoleIds == null || RoleIds.Count == 0
        ? string.Empty
        : string.Join(", ", RoleIds);
}

public class GroupBanEntry
{
    public string UserId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string? BannedAt { get; set; }
    public string? ExpiresAt { get; set; }
    public bool IsInstanceBan { get; set; }
    public bool WasMember { get; set; }

    public string BanTypeDisplay => IsInstanceBan ? "Instance Ban" : "Group Ban";
    public string MembershipDisplay => WasMember ? "Was Member" : "Not Member";

    // DateTime property for proper sorting
    public DateTime BannedAtDateTime
    {
        get
        {
            if (DateTime.TryParse(BannedAt, out var date))
                return date;
            return DateTime.MinValue;
        }
    }
}

public class GroupJoinRequest
{
    public string UserId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? ProfilePicUrl { get; set; }
    public string? CreatedAt { get; set; }
    public bool IsAgeVerified { get; set; }
    public List<string> Tags { get; set; } = [];
}

public class GroupRole
{
    public string RoleId { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public List<string> Permissions { get; set; } = [];
}

public class UserDetails
{
    public string UserId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? Bio { get; set; }
    public string? ProfilePicUrl { get; set; }
    public List<string> Badges { get; set; } = [];
    public List<string> Tags { get; set; } = [];
    public bool IsAgeVerified { get; set; }
    /// <summary>UTC timestamp of the user's last VRChat login (last_login field from API).</summary>
    public DateTime? LastLogin { get; set; }
}

public class UserSearchResult
{
    public string UserId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? ProfilePicUrl { get; set; }
    public string? StatusDescription { get; set; }
    public bool IsAgeVerified { get; set; }
    public List<string> Tags { get; set; } = [];
}

public class GroupMemberApiResult
{
    public string UserId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? JoinedAt { get; set; }
    public List<string> RoleIds { get; set; } = [];
    public bool IsRepresenting { get; set; }
}

public class GroupEventCreateRequest
{
    [JsonProperty("title")]
    public string Title { get; set; } = string.Empty;

    [JsonProperty("startsAt")]
    public DateTime StartsAt { get; set; }

    [JsonProperty("description")]
    public string Description { get; set; } = string.Empty;

    [JsonProperty("endsAt")]
    public DateTime EndsAt { get; set; }

    [JsonProperty("category")]
    public string Category { get; set; } = string.Empty;

    [JsonProperty("sendCreationNotification")]
    public bool SendCreationNotification { get; set; }

    [JsonProperty("accessType")]
    public string AccessType { get; set; } = "public";

    [JsonProperty("languages")]
    public List<string>? Languages { get; set; }

    [JsonProperty("platforms")]
    public List<string>? Platforms { get; set; }

    [JsonProperty("tags")]
    public List<string>? Tags { get; set; }

    [JsonProperty("imageId")]
    public string? ImageId { get; set; }
}

public class GroupCalendarEvent
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string AccessType { get; set; } = "public";
    public DateTime StartsAt { get; set; }
    public DateTime EndsAt { get; set; }
    public string OwnerId { get; set; } = string.Empty;
    public string? ImageId { get; set; }
    public string? ImageUrl { get; set; }
    public bool SendCreationNotification { get; set; }
    public bool IsDraft { get; set; }
    public List<string> Languages { get; set; } = [];
    public List<string> Platforms { get; set; } = [];
    public List<string> Tags { get; set; } = [];
    public List<string> RoleIds { get; set; } = [];
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? DeletedAt { get; set; }
}

internal class GroupEventListResponse
{
    public List<GroupCalendarEvent> Results { get; set; } = [];
    public int TotalCount { get; set; }
    public bool HasNext { get; set; }
}

public class WorldInfo
{
    [JsonProperty("id")]
    public string Id { get; set; } = string.Empty;

    [JsonProperty("name")]
    public string Name { get; set; } = string.Empty;

    [JsonProperty("authorName")]
    public string AuthorName { get; set; } = string.Empty;

    [JsonProperty("capacity")]
    public int Capacity { get; set; }

    [JsonProperty("imageUrl")]
    public string? ImageUrl { get; set; }

    [JsonProperty("thumbnailImageUrl")]
    public string? ThumbnailImageUrl { get; set; }
}

public class FriendInfo
{
    public string UserId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? ProfilePicUrl { get; set; }
    public string? StatusDescription { get; set; }
    public string Status { get; set; } = "offline";
    public string Location { get; set; } = string.Empty;
    public bool IsAgeVerified { get; set; }
    public List<string> Tags { get; set; } = [];

    public bool IsOnline => Status == "active" || Status == "join me" || Status == "ask me";
    public bool IsInInstance => !string.IsNullOrEmpty(Location) && Location != "offline" && Location != "private";
}

public class InstanceDetails
{
    public string InstanceId { get; set; } = string.Empty;
    public string WorldId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Region { get; set; } = string.Empty;
    public int Capacity { get; set; }
    public int UserCount { get; set; }
    public string? OwnerId { get; set; }
    public List<string> Tags { get; set; } = [];
}


