using System.Text.Json;
using VRCGroupTools.Data;
using VRCGroupTools.Data.Models;

namespace VRCGroupTools.Services;

public interface ICacheService
{
    Task InitializeAsync();

    // Generic cache operations
    Task SaveAsync<T>(string key, T data);
    Task<T?> LoadAsync<T>(string key);
    Task<bool> ExistsAsync(string key);
    Task DeleteAsync(string key);
    Task ClearAllAsync();

    // Secure storage for credentials
    Task SaveSecureAsync(string key, string data);
    Task<string?> LoadSecureAsync(string key);
    Task ClearSecureAsync();

    // Audit log specific
    Task SaveAuditLogsAsync(string groupId, List<AuditLogEntry> logs);
    Task<List<AuditLogEntry>> LoadAuditLogsAsync(string groupId);
    Task<List<AuditLogEntry>> SearchAuditLogsAsync(string groupId, string? searchQuery = null, string? eventType = null, DateTime? fromDate = null, DateTime? toDate = null);
    Task<int> AppendAuditLogsAsync(string groupId, List<AuditLogEntry> newLogs);
    Task<DateTime?> GetLastAuditLogTimestampAsync(string groupId);
    Task<int> GetAuditLogCountAsync(string groupId);
    Task<List<AuditLogEntry>> GetUnsentDiscordLogsAsync(string groupId, int limit = 100);
    Task MarkLogAsSentToDiscordAsync(string auditLogId);
    Task MarkLogsAsSentToDiscordAsync(IEnumerable<string> auditLogIds);

    // Group Members
    Task SaveGroupMembersAsync(string groupId, List<GroupMemberInfo> members);
    Task<List<GroupMemberInfo>> LoadGroupMembersAsync(string groupId);

    // Users
    Task SaveUserAsync(UserInfo user);
    Task<UserInfo?> LoadUserAsync(string userId);
}

/// <summary>
/// Simple model for audit log entries used throughout the app
/// </summary>
public class AuditLogEntry
{
    public string Id { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? ActorId { get; set; }
    public string? ActorName { get; set; }
    public string? TargetId { get; set; }
    public string? TargetName { get; set; }
    public DateTime CreatedAt { get; set; }
    public string? EventColor { get; set; }
    public string? RawData { get; set; }
    public string? InstanceId { get; set; }
    public string? WorldName { get; set; }
}

/// <summary>
/// Simple model for group members
/// </summary>
public class GroupMemberInfo
{
    public string UserId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? ThumbnailUrl { get; set; }
    public string? RoleId { get; set; }
    public string? RoleName { get; set; }
    public DateTime JoinedAt { get; set; }
    public bool HasBadge { get; set; }
}

/// <summary>
/// Simple model for user info
/// </summary>
public class UserInfo
{
    public string UserId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? ThumbnailUrl { get; set; }
    public string? Status { get; set; }
    public string? StatusDescription { get; set; }
    public string? Bio { get; set; }
    public bool IsPlus { get; set; }
    public string? RawData { get; set; }
}

/// <summary>
/// Cached credentials for Remember Me
/// </summary>
public class CachedCredentials
{
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

/// <summary>Health of a saved account's stored session.</summary>
public enum AccountSessionStatus
{
    /// <summary>Not yet checked.</summary>
    Unknown,
    /// <summary>Session cookie was validated successfully.</summary>
    Ok,
    /// <summary>Cookie is expired but credentials are saved — silent re-login is possible.</summary>
    NeedsReLogin,
    /// <summary>Cookie is expired and no credentials are saved — manual 2FA needed.</summary>
    NeedsManualAuth,
}

/// <summary>
/// Cached session for auto-login
/// </summary>
public class CachedSession
{
    public string AuthCookie { get; set; } = string.Empty;
    public string? TwoFactorAuth { get; set; }
    public string? UserId { get; set; }
    public string? DisplayName { get; set; }
    public DateTime ExpiresAt { get; set; }
}

/// <summary>
/// Registry of saved VRChat accounts (sessions). App group/settings stay shared; only auth is per-account.
/// </summary>
public class VrChatAccountRegistry
{
    public const string CacheKey = "vrchat_accounts_v1";

    /// <summary>UserId of the account last successfully used (for auto-restore).</summary>
    public string? LastActiveUserId { get; set; }

    public List<SavedVrChatAccount> Accounts { get; set; } = [];
}

public class SavedVrChatAccount : System.ComponentModel.INotifyPropertyChanged
{
    public string UserId { get; set; } = string.Empty;
    /// <summary>VRChat login username/email used on the login form.</summary>
    public string LoginUsername { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public DateTime LastUsedAtUtc { get; set; }
    public bool HasRememberedCredentials { get; set; }

    private string _emailLabel = string.Empty;
    public string EmailLabel
    {
        get => _emailLabel;
        set
        {
            if (_emailLabel == value) return;
            _emailLabel = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(EmailLabel)));
        }
    }

    /// <summary>VRChat --profile=N slot (0-9). Null means not yet assigned.</summary>
    public int? VrchatProfileSlot { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string ProfileSlotLabel => VrchatProfileSlot.HasValue ? $"Profile {VrchatProfileSlot}" : "";

    /// <summary>When true, this account is excluded from burst inviting until resumed.</summary>
    private bool _isPausedForInviting;
    public bool IsPausedForInviting
    {
        get => _isPausedForInviting;
        set
        {
            if (_isPausedForInviting == value) return;
            _isPausedForInviting = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsPausedForInviting)));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(PauseButtonLabel)));
        }
    }

    /// <summary>Runtime-only label for the pause/resume button — not persisted.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string PauseButtonLabel => IsPausedForInviting ? "Resume" : "Pause";

    /// <summary>True when LoginUsername is non-empty and differs from DisplayName — drives the subtitle line in the dropdown.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsLoginUsernameDistinct =>
        !string.IsNullOrWhiteSpace(LoginUsername) &&
        !string.Equals(LoginUsername, DisplayName, StringComparison.OrdinalIgnoreCase);

    private AccountSessionStatus _sessionStatus = AccountSessionStatus.Unknown;
    /// <summary>Runtime-only session health — not persisted.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public AccountSessionStatus SessionStatus
    {
        get => _sessionStatus;
        set
        {
            if (_sessionStatus == value) return;
            _sessionStatus = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(SessionStatus)));
        }
    }

    public DateTime? LastRefreshedAtUtc { get; set; }

    private string _trustRank = "Unknown";
    public string TrustRank
    {
        get => _trustRank;
        set
        {
            if (_trustRank == value) return;
            _trustRank = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(TrustRank)));
        }
    }

    private string _currentStatus = "offline";
    public string CurrentStatus
    {
        get => _currentStatus;
        set
        {
            if (_currentStatus == value) return;
            _currentStatus = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CurrentStatus)));
        }
    }

    private string _statusDescription = "";
    public string StatusDescription
    {
        get => _statusDescription;
        set
        {
            if (_statusDescription == value) return;
            _statusDescription = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(StatusDescription)));
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    private string? _authToken;
    [System.Text.Json.Serialization.JsonIgnore]
    public string? AuthToken
    {
        get => _authToken;
        set
        {
            if (_authToken == value) return;
            _authToken = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(AuthToken)));
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    private bool _showAuthToken;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ShowAuthToken
    {
        get => _showAuthToken;
        set
        {
            if (_showAuthToken == value) return;
            _showAuthToken = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowAuthToken)));
        }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}


public static class VrChatAccountStorageKeys
{
    public static string SessionFor(string userId) => $"vrchat_account_session_{userId}";
    public static string CredentialsFor(string userId) => $"vrchat_account_credentials_{userId}";
}

public class CacheService : ICacheService
{
    private readonly IDatabaseService _db;

    public CacheService(IDatabaseService databaseService)
    {
        _db = databaseService;
        LoggingService.Debug("CACHE", "CacheService initialized — backed by SQLite via DatabaseService");
    }

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
    }

    #region Generic Cache Operations

    public async Task SaveAsync<T>(string key, T data)
    {
        var json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
        await _db.SaveSettingAsync(key, json);
        LoggingService.Debug("CACHE", $"Saved cache entry: {key}");
    }

    public async Task<T?> LoadAsync<T>(string key)
    {
        var json = await _db.GetSettingAsync(key);
        if (string.IsNullOrEmpty(json))
            return default;

        try
        {
            return JsonSerializer.Deserialize<T>(json);
        }
        catch (Exception ex)
        {
            LoggingService.Error("CACHE", ex, $"Failed to deserialize cached entry for key '{key}'");
            return default;
        }
    }

    public async Task<bool> ExistsAsync(string key)
    {
        var value = await _db.GetSettingAsync(key);
        return !string.IsNullOrEmpty(value);
    }

    public async Task DeleteAsync(string key)
    {
        // Save empty value to effectively delete
        await _db.SaveSettingAsync(key, string.Empty);
        LoggingService.Debug("CACHE", $"Deleted cache entry: {key}");
    }

    public async Task ClearAllAsync()
    {
        LoggingService.Info("CACHE", "Clearing all secure storage entries from the database");
        await _db.ClearAllSecureAsync();
    }

    #endregion

    #region Secure Storage

    public async Task SaveSecureAsync(string key, string data)
    {
        await _db.SaveSecureAsync(key, data);
        LoggingService.Debug("CACHE", $"Saved encrypted secure entry: {key}");
    }

    public async Task<string?> LoadSecureAsync(string key)
    {
        var result = await _db.GetSecureAsync(key);
        LoggingService.Debug("CACHE", $"Loaded secure entry '{key}': {(result != null ? "found" : "not found")}");
        return result;
    }

    public async Task ClearSecureAsync()
    {
        await _db.ClearAllSecureAsync();
        LoggingService.Info("CACHE", "Cleared all secure data from the database");
    }

    #endregion

    #region Audit Logs

    public async Task SaveAuditLogsAsync(string groupId, List<AuditLogEntry> logs)
    {
        var entities = logs.Select(l => new AuditLogEntity
        {
            AuditLogId = l.Id,
            GroupId = groupId,
            EventType = l.EventType,
            Description = l.Description,
            ActorId = l.ActorId,
            ActorName = l.ActorName,
            TargetId = l.TargetId,
            TargetName = l.TargetName,
            CreatedAt = l.CreatedAt,
            RawData = l.RawData
        });

        await _db.SaveAuditLogsAsync(entities);
    }

    public async Task<List<AuditLogEntry>> LoadAuditLogsAsync(string groupId)
    {
        var entities = await _db.GetAuditLogsAsync(groupId);
        return [.. entities.Select(EntityToEntry)];
    }

    public async Task<List<AuditLogEntry>> SearchAuditLogsAsync(
        string groupId,
        string? searchQuery = null,
        string? eventType = null,
        DateTime? fromDate = null,
        DateTime? toDate = null)
    {
        var entities = await _db.SearchAuditLogsAsync(groupId, searchQuery, eventType, fromDate, toDate);
        return [.. entities.Select(EntityToEntry)];
    }

    public async Task<int> AppendAuditLogsAsync(string groupId, List<AuditLogEntry> newLogs)
    {
        if (newLogs.Count == 0) return 0;

        var entities = newLogs.Select(l => new AuditLogEntity
        {
            AuditLogId = l.Id,
            GroupId = groupId,
            EventType = l.EventType,
            Description = l.Description,
            ActorId = l.ActorId,
            ActorName = l.ActorName,
            TargetId = l.TargetId,
            TargetName = l.TargetName,
            CreatedAt = l.CreatedAt,
            RawData = l.RawData,
            InstanceId = l.InstanceId,
            WorldName = l.WorldName
        });

        return await _db.SaveAuditLogsAsync(entities);
    }

    public async Task<DateTime?> GetLastAuditLogTimestampAsync(string groupId)
    {
        return await _db.GetLastAuditLogTimestampAsync(groupId);
    }

    public async Task<int> GetAuditLogCountAsync(string groupId)
    {
        return await _db.GetAuditLogCountAsync(groupId);
    }

    public async Task<List<AuditLogEntry>> GetUnsentDiscordLogsAsync(string groupId, int limit = 100)
    {
        var entities = await _db.GetUnsentDiscordLogsAsync(groupId, limit);
        return [.. entities.Select(EntityToEntry)];
    }

    public async Task MarkLogAsSentToDiscordAsync(string auditLogId)
    {
        await _db.MarkLogAsSentToDiscordAsync(auditLogId);
    }

    public async Task MarkLogsAsSentToDiscordAsync(IEnumerable<string> auditLogIds)
    {
        await _db.MarkLogsAsSentToDiscordAsync(auditLogIds);
    }

    private static AuditLogEntry EntityToEntry(AuditLogEntity entity)
    {
        return new AuditLogEntry
        {
            Id = entity.AuditLogId,
            EventType = entity.EventType,
            Description = entity.Description,
            ActorId = entity.ActorId,
            ActorName = entity.ActorName,
            TargetId = entity.TargetId,
            TargetName = entity.TargetName,
            CreatedAt = entity.CreatedAt,
            EventColor = GetEventColor(entity.EventType),
            RawData = entity.RawData,
            InstanceId = entity.InstanceId,
            WorldName = entity.WorldName
        };
    }

    private static string GetEventColor(string eventType)
    {
        return eventType.ToLower() switch
        {
            var t when t.Contains("join") => "#4CAF50",
            var t when t.Contains("leave") => "#FF9800",
            var t when t.Contains("kick") => "#f44336",
            var t when t.Contains("ban") => "#B71C1C",
            var t when t.Contains("unban") => "#81C784",
            var t when t.Contains("role") => "#2196F3",
            var t when t.Contains("announcement") => "#9C27B0",
            var t when t.Contains("invite") => "#00BCD4",
            _ => "#607D8B"
        };
    }

    #endregion

    #region Group Members

    public async Task SaveGroupMembersAsync(string groupId, List<GroupMemberInfo> members)
    {
        var entities = members.Select(m => new GroupMemberEntity
        {
            GroupId = groupId,
            UserId = m.UserId,
            DisplayName = m.DisplayName,
            ThumbnailUrl = m.ThumbnailUrl,
            RoleId = m.RoleId,
            RoleName = m.RoleName,
            JoinedAt = m.JoinedAt,
            HasBadge = m.HasBadge
        });

        await _db.SaveGroupMembersAsync(entities);
        LoggingService.Debug("CACHE", $"Saved {members.Count} group member(s) for group {groupId}");
    }

    public async Task<List<GroupMemberInfo>> LoadGroupMembersAsync(string groupId)
    {
        var entities = await _db.GetGroupMembersAsync(groupId);
        return [.. entities.Select(e => new GroupMemberInfo
        {
            UserId = e.UserId,
            DisplayName = e.DisplayName ?? string.Empty,
            ThumbnailUrl = e.ThumbnailUrl,
            RoleId = e.RoleId,
            RoleName = e.RoleName,
            JoinedAt = e.JoinedAt,
            HasBadge = e.HasBadge
        })];
    }

    #endregion

    #region Users

    public async Task SaveUserAsync(UserInfo user)
    {
        var entity = new UserEntity
        {
            UserId = user.UserId,
            DisplayName = user.DisplayName,
            ThumbnailUrl = user.ThumbnailUrl,
            Status = user.Status,
            StatusDescription = user.StatusDescription,
            Bio = user.Bio,
            IsPlus = user.IsPlus,
            RawData = user.RawData
        };

        await _db.SaveUserAsync(entity);
        LoggingService.Debug("CACHE", $"Saved user profile to cache: {user.DisplayName} ({user.UserId})");
    }

    public async Task<UserInfo?> LoadUserAsync(string userId)
    {
        var entity = await _db.GetUserAsync(userId);
        if (entity == null)
            return null;

        return new UserInfo
        {
            UserId = entity.UserId,
            DisplayName = entity.DisplayName,
            ThumbnailUrl = entity.ThumbnailUrl,
            Status = entity.Status,
            StatusDescription = entity.StatusDescription,
            Bio = entity.Bio,
            IsPlus = entity.IsPlus,
            RawData = entity.RawData
        };
    }

    #endregion
}
