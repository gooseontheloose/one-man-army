using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using VRCGroupTools.Data.Models;
using VRCGroupTools.Services;

namespace VRCGroupTools.Data;

public interface IDatabaseService
{
    Task InitializeAsync();

    // Audit Logs
    Task<List<AuditLogEntity>> GetAuditLogsAsync(string groupId, int limit = 1000, int offset = 0);
    Task<List<AuditLogEntity>> SearchAuditLogsAsync(string groupId, string? searchQuery = null, string? eventType = null, DateTime? fromDate = null, DateTime? toDate = null);
    Task<int> SaveAuditLogsAsync(IEnumerable<AuditLogEntity> logs);
    Task<DateTime?> GetLastAuditLogTimestampAsync(string groupId);
    Task<int> GetAuditLogCountAsync(string groupId);
    Task<List<AuditLogEntity>> GetUnsentDiscordLogsAsync(string groupId, int limit = 100);
    Task MarkLogAsSentToDiscordAsync(string auditLogId);
    Task MarkLogsAsSentToDiscordAsync(IEnumerable<string> auditLogIds);

    // Invite Attempts (separate DB for users already attempted)
    Task SaveInviteAttemptAsync(string groupId, string userId, string? displayName, bool success, string? errorMessage = null);
    Task SaveInviteAttemptsAsync(string groupId, IEnumerable<InviteAttemptRecord> attempts, Action<int, int>? progress = null);
    Task AppendInviteTrackingAsync(
        string groupId,
        IEnumerable<InviteAttemptRecord> invitedUsers,
        IEnumerable<InviteAttemptRecord> alreadyInGroupUsers);
    Task<int> GetTotalInvitedMembersAsync(string groupId);
    Task<bool> SaveGroupInviteSentAsync(string groupId, string userId, string? displayName, DateTime invitedAtUtc);
    Task<HashSet<string>> GetInviteAttemptedUserIdsAsync(string groupId);
    /// <summary>Returns true if InviteAttempts has this user flagged as already a group member (loaded via Load Members to DB).</summary>
    Task<bool> IsUserAlreadyInGroupCacheAsync(string groupId, string userId);
    Task<int> CleanupInviteAttemptsAsync(DateTime cutoffUtc);

    // Group Members
    Task<List<GroupMemberEntity>> GetGroupMembersAsync(string groupId);
    Task<GroupMemberEntity?> GetGroupMemberAsync(string groupId, string userId);
    Task SaveGroupMemberAsync(GroupMemberEntity member);
    Task SaveGroupMembersAsync(IEnumerable<GroupMemberEntity> members);

    // Users
    Task<UserEntity?> GetUserAsync(string userId);
    Task SaveUserAsync(UserEntity user);

    // Secure Storage (credentials, session)
    Task SaveSecureAsync(string key, string value, DateTime? expiresAt = null);
    Task<string?> GetSecureAsync(string key);
    Task DeleteSecureAsync(string key);
    Task ClearAllSecureAsync();

    // App Settings
    Task SaveSettingAsync(string key, string value);
    Task<string?> GetSettingAsync(string key);
    Task<T?> GetSettingAsync<T>(string key) where T : class;
    Task SaveSettingAsync<T>(string key, T value) where T : class;
}

public class DatabaseService : IDatabaseService
{
    private readonly string _appDataPath;
    private readonly string _inviteAttemptsDirPath;
    private bool _initialized;

    public DatabaseService()
    {
        _appDataPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VRCGroupTools"
        );
        Directory.CreateDirectory(_appDataPath);
        _inviteAttemptsDirPath = Path.Combine(_appDataPath, "invite-attempts");
        Directory.CreateDirectory(_inviteAttemptsDirPath);
        LoggingService.Debug("DB", $"Data folder: {_appDataPath}");
    }

    public async Task InitializeAsync()
    {
        if (_initialized) return;

        try
        {
            using var context = new AppDbContext();
            await context.Database.EnsureCreatedAsync();

            // Add missing columns for existing databases
            await MigrateSchemaAsync(context);

            LoggingService.Success("DB", "Database initialized and schema is up to date");
            _initialized = true;
        }
        catch (Exception ex)
        {
            LoggingService.Error("DB", ex, "Database initialization failed — the app may not function correctly");
            throw;
        }
    }

    private string GetInviteAttemptsDbPath(string groupId)
    {
        var safeGroupId = groupId;
        foreach (var ch in Path.GetInvalidFileNameChars())
        {
            safeGroupId = safeGroupId.Replace(ch, '_');
        }

        return Path.Combine(_inviteAttemptsDirPath, $"{safeGroupId}.db");
    }

    private async Task EnsureInviteAttemptsDatabaseAsync(string groupId)
    {
        if (string.IsNullOrWhiteSpace(groupId))
            return;

        var dbPath = GetInviteAttemptsDbPath(groupId);
        await using var connection = new SqliteConnection($"Data Source={dbPath}");
        await connection.OpenAsync();

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS InviteAttempts (
    UserId TEXT NOT NULL,
    DisplayName TEXT,
    FirstAttemptAtUtc TEXT NOT NULL,
    LastAttemptAtUtc TEXT NOT NULL,
    AttemptCount INTEGER NOT NULL DEFAULT 1,
    LastSuccess INTEGER NOT NULL DEFAULT 0,
    LastErrorMessage TEXT,
    PRIMARY KEY (UserId)
);
CREATE INDEX IF NOT EXISTS IX_InviteAttempts_LastAttemptAtUtc
    ON InviteAttempts(LastAttemptAtUtc);

CREATE TABLE IF NOT EXISTS GroupMembers (
    UserId TEXT NOT NULL,
    DisplayName TEXT,
    ThumbnailUrl TEXT,
    RoleId TEXT,
    RoleName TEXT,
    HasBadge INTEGER NOT NULL DEFAULT 0,
    LastUpdated TEXT NOT NULL,
    PRIMARY KEY (UserId)
);

CREATE TABLE IF NOT EXISTS GroupInviteSent (
    UserId TEXT NOT NULL,
    DisplayName TEXT,
    InvitedAt TEXT NOT NULL,
    PRIMARY KEY (UserId)
);
CREATE INDEX IF NOT EXISTS IX_GroupInviteSent_InvitedAt
    ON GroupInviteSent(InvitedAt);
";
        await cmd.ExecuteNonQueryAsync();
    }


    private async Task MigrateSchemaAsync(AppDbContext context)
    {
        try
        {
            var connection = context.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open)
                await connection.OpenAsync();

            // ---- AuditLogs schema check ----
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA table_info(AuditLogs)";

                var hasDiscordSentAt = false;
                var hasInstanceId = false;
                var hasWorldName = false;

                using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var columnName = reader.GetString(1);
                    if (columnName == "DiscordSentAt") hasDiscordSentAt = true;
                    else if (columnName == "InstanceId") hasInstanceId = true;
                    else if (columnName == "WorldName") hasWorldName = true;
                }

                if (!hasDiscordSentAt)
                {
                    using var alter = connection.CreateCommand();
                    alter.CommandText = "ALTER TABLE AuditLogs ADD COLUMN DiscordSentAt TEXT NULL";
                    await alter.ExecuteNonQueryAsync();
                }

                if (!hasInstanceId)
                {
                    using var alter = connection.CreateCommand();
                    alter.CommandText = "ALTER TABLE AuditLogs ADD COLUMN InstanceId TEXT NULL";
                    await alter.ExecuteNonQueryAsync();
                }

                if (!hasWorldName)
                {
                    using var alter = connection.CreateCommand();
                    alter.CommandText = "ALTER TABLE AuditLogs ADD COLUMN WorldName TEXT NULL";
                    await alter.ExecuteNonQueryAsync();
                }
            }

            // ---- MemberBackups table ----
            using (var tableCheck = connection.CreateCommand())
            {
                tableCheck.CommandText =
                    "SELECT name FROM sqlite_master WHERE type='table' AND name='MemberBackups'";
                var tableName = await tableCheck.ExecuteScalarAsync();

                if (tableName == null)
                {
                    using var createTable = connection.CreateCommand();
                    createTable.CommandText = @"
CREATE TABLE IF NOT EXISTS MemberBackups (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    BackupId TEXT NOT NULL,
    GroupId TEXT NOT NULL,
    UserId TEXT NOT NULL,
    DisplayName TEXT,
    ProfilePicUrl TEXT,
    RoleIds TEXT,
    RoleNames TEXT,
    JoinedAt TEXT,
    BackupCreatedAt TEXT NOT NULL,
    BackupDescription TEXT,
    WasReInvited INTEGER NOT NULL,
    ReInvitedAt TEXT,
    IsCurrentMember INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS IX_MemberBackups_BackupId ON MemberBackups(BackupId);
CREATE INDEX IF NOT EXISTS IX_MemberBackups_GroupId ON MemberBackups(GroupId);
CREATE INDEX IF NOT EXISTS IX_MemberBackups_BackupId_UserId ON MemberBackups(BackupId, UserId);
CREATE INDEX IF NOT EXISTS IX_MemberBackups_BackupCreatedAt ON MemberBackups(BackupCreatedAt);
CREATE INDEX IF NOT EXISTS IX_MemberBackups_WasReInvited ON MemberBackups(WasReInvited);
";
                    await createTable.ExecuteNonQueryAsync();
                }
            }

            // ---- GroupInviteSent table ----
            using (var groupInviteTableCheck = connection.CreateCommand())
            {
                groupInviteTableCheck.CommandText =
                    "SELECT name FROM sqlite_master WHERE type='table' AND name='GroupInviteSent'";
                var groupInviteTableName = await groupInviteTableCheck.ExecuteScalarAsync();

                if (groupInviteTableName == null)
                {
                    using var createGroupInvite = connection.CreateCommand();
                    createGroupInvite.CommandText = @"
CREATE TABLE IF NOT EXISTS GroupInviteSent (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    GroupId TEXT NOT NULL,
    UserId TEXT NOT NULL,
    DisplayName TEXT,
    InvitedAt TEXT NOT NULL
);
";
                    await createGroupInvite.ExecuteNonQueryAsync();
                }
            }

            // ---- Ensure inviter columns exist for older DBs ----
            bool hasInviterId = false;
            bool hasInviterName = false;

            using (var pendingColsCmd = connection.CreateCommand())
            {
                pendingColsCmd.CommandText = "PRAGMA table_info(PendingGroupInvites)";
                using var reader = await pendingColsCmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var col = reader.GetString(1);
                    if (col == "InviterId") hasInviterId = true;
                    if (col == "InviterName") hasInviterName = true;
                }
            }

            if (!hasInviterId)
            {
                using var alter = connection.CreateCommand();
                alter.CommandText = "ALTER TABLE PendingGroupInvites ADD COLUMN InviterId TEXT NULL";
                await alter.ExecuteNonQueryAsync();
            }

            if (!hasInviterName)
            {
                using var alter = connection.CreateCommand();
                alter.CommandText = "ALTER TABLE PendingGroupInvites ADD COLUMN InviterName TEXT NULL";
                await alter.ExecuteNonQueryAsync();
            }

            // ---- Indexes ----
            using (var idx1 = connection.CreateCommand())
            {
                idx1.CommandText =
                    "CREATE INDEX IF NOT EXISTS IX_PendingGroupInvites_GroupId ON PendingGroupInvites(GroupId)";
                await idx1.ExecuteNonQueryAsync();
            }

            using (var idx2 = connection.CreateCommand())
            {
                idx2.CommandText =
                    "CREATE INDEX IF NOT EXISTS IX_PendingGroupInvites_InvitedAtUtc ON PendingGroupInvites(InvitedAtUtc)";
                await idx2.ExecuteNonQueryAsync();
            }

            using (var idx3 = connection.CreateCommand())
            {
                idx3.CommandText =
                    "CREATE UNIQUE INDEX IF NOT EXISTS IX_GroupInviteSent_GroupId_UserId ON GroupInviteSent(GroupId, UserId)";
                await idx3.ExecuteNonQueryAsync();
            }

            using (var idx4 = connection.CreateCommand())
            {
                idx4.CommandText =
                    "CREATE INDEX IF NOT EXISTS IX_GroupInviteSent_GroupId ON GroupInviteSent(GroupId)";
                await idx4.ExecuteNonQueryAsync();
            }

            using (var idx5 = connection.CreateCommand())
            {
                idx5.CommandText =
                    "CREATE INDEX IF NOT EXISTS IX_GroupInviteSent_UserId ON GroupInviteSent(UserId)";
                await idx5.ExecuteNonQueryAsync();
            }

            using (var idx6 = connection.CreateCommand())
            {
                idx6.CommandText =
                    "CREATE INDEX IF NOT EXISTS IX_GroupInviteSent_InvitedAt ON GroupInviteSent(InvitedAt)";
                await idx6.ExecuteNonQueryAsync();
            }

            LoggingService.Success("DB", "Schema migration complete — all tables and indexes are in place");
        }
        catch (Exception ex)
        {
            LoggingService.Error("DB", ex, "CRITICAL: Schema migration failed — database may be in an inconsistent state");
            throw new InvalidOperationException(
                "Failed to migrate database schema. Please check the error log.", ex);
        }
    }
    #region Audit Logs
    public async Task<List<AuditLogEntity>> GetAuditLogsAsync(string groupId, int limit = 1000, int offset = 0)
    {
        using var context = new AppDbContext();
        return await context.AuditLogs
            .Where(l => l.GroupId == groupId)
            .OrderByDescending(l => l.CreatedAt)
            .Skip(offset)
            .Take(limit)
            .ToListAsync();
    }

    public async Task<List<AuditLogEntity>> SearchAuditLogsAsync(
        string groupId,
        string? searchQuery = null,
        string? eventType = null,
        DateTime? fromDate = null,
        DateTime? toDate = null)
    {
        using var context = new AppDbContext();

        var query = context.AuditLogs.Where(l => l.GroupId == groupId);

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            var search = searchQuery.ToLower();
            query = query.Where(l =>
                l.Description.ToLower().Contains(search) ||
                (l.ActorName != null && l.ActorName.ToLower().Contains(search)) ||
                (l.TargetName != null && l.TargetName.ToLower().Contains(search)));
        }

        if (!string.IsNullOrWhiteSpace(eventType) && eventType != "All")
        {
            query = query.Where(l => l.EventType.Contains(eventType));
        }

        if (fromDate.HasValue)
        {
            query = query.Where(l => l.CreatedAt >= fromDate.Value);
        }

        if (toDate.HasValue)
        {
            var endOfDay = toDate.Value.Date.AddDays(1).AddTicks(-1);
            query = query.Where(l => l.CreatedAt <= endOfDay);
        }

        return await query
            .OrderByDescending(l => l.CreatedAt)
            .Take(10000) // Safety limit
            .ToListAsync();
    }

    public async Task<int> SaveAuditLogsAsync(IEnumerable<AuditLogEntity> logs)
    {
        // Ensure database is initialized with latest schema
        await InitializeAsync();


        using var context = new AppDbContext();
        var saved = 0;

        foreach (var log in logs)
        {
            // Check if already exists
            var exists = await context.AuditLogs
                .AnyAsync(l => l.AuditLogId == log.AuditLogId);

            if (!exists)
            {
                log.InsertedAt = DateTime.UtcNow;
                context.AuditLogs.Add(log);
                saved++;
            }
        }

        if (saved > 0)
        {
            await context.SaveChangesAsync();
            LoggingService.Success("DB", $"Saved {saved} new audit log(s) to the database");
        }

        return saved;
    }

    public async Task<DateTime?> GetLastAuditLogTimestampAsync(string groupId)
    {
        using var context = new AppDbContext();
        return await context.AuditLogs
            .Where(l => l.GroupId == groupId)
            .OrderByDescending(l => l.CreatedAt)
            .Select(l => (DateTime?)l.CreatedAt)
            .FirstOrDefaultAsync();
    }

    public async Task<int> GetAuditLogCountAsync(string groupId)
    {
        using var context = new AppDbContext();
        return await context.AuditLogs.CountAsync(l => l.GroupId == groupId);
    }

    public async Task<List<AuditLogEntity>> GetUnsentDiscordLogsAsync(string groupId, int limit = 100)
    {
        using var context = new AppDbContext();
        return await context.AuditLogs
            .Where(l => l.GroupId == groupId && l.DiscordSentAt == null)
            .OrderByDescending(l => l.CreatedAt)
            .Take(limit)
            .ToListAsync();
    }

    public async Task MarkLogAsSentToDiscordAsync(string auditLogId)
    {
        using var context = new AppDbContext();
        var log = await context.AuditLogs.FirstOrDefaultAsync(l => l.AuditLogId == auditLogId);
        if (log != null)
        {
            log.DiscordSentAt = DateTime.UtcNow;
            await context.SaveChangesAsync();
        }
    }

    public async Task MarkLogsAsSentToDiscordAsync(IEnumerable<string> auditLogIds)
    {
        using var context = new AppDbContext();
        var logs = await context.AuditLogs
            .Where(l => auditLogIds.Contains(l.AuditLogId))
            .ToListAsync();

        foreach (var log in logs)
        {
            log.DiscordSentAt = DateTime.UtcNow;
        }

        if (logs.Any())
        {
            await context.SaveChangesAsync();
            LoggingService.Debug("DB", $"Marked {logs.Count} audit log(s) as sent to Discord");
        }
    }

    #endregion

    #region Invite Attempts

    public async Task SaveInviteAttemptAsync(string groupId, string userId, string? displayName, bool success, string? errorMessage = null)
    {
        await InitializeAsync();

        if (string.IsNullOrWhiteSpace(groupId) || string.IsNullOrWhiteSpace(userId))
            return;

        await EnsureInviteAttemptsDatabaseAsync(groupId);
        var nowStr = DateTime.UtcNow.ToString("o");
        var dbPath = GetInviteAttemptsDbPath(groupId);

        await using var connection = new SqliteConnection($"Data Source={dbPath}");
        await connection.OpenAsync();

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
INSERT INTO InviteAttempts
    (UserId, DisplayName, FirstAttemptAtUtc, LastAttemptAtUtc, AttemptCount, LastSuccess, LastErrorMessage)
VALUES
    ($userId, $displayName, $nowUtc, $nowUtc, 1, $lastSuccess, $lastErrorMessage)
ON CONFLICT(UserId) DO UPDATE SET
    DisplayName = COALESCE(excluded.DisplayName, InviteAttempts.DisplayName),
    LastAttemptAtUtc = excluded.LastAttemptAtUtc,
    AttemptCount = InviteAttempts.AttemptCount + 1,
    LastSuccess = excluded.LastSuccess,
    LastErrorMessage = excluded.LastErrorMessage;
";
        cmd.Parameters.AddWithValue("$userId", userId);
        cmd.Parameters.AddWithValue("$displayName", (object?)displayName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$nowUtc", nowStr);
        cmd.Parameters.AddWithValue("$lastSuccess", success ? 1 : 0);
        cmd.Parameters.AddWithValue("$lastErrorMessage", (object?)errorMessage ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task SaveInviteAttemptsAsync(string groupId, IEnumerable<InviteAttemptRecord> attempts, Action<int, int>? progress = null)
    {
        await InitializeAsync();

        if (string.IsNullOrWhiteSpace(groupId) || attempts == null)
            return;

        var list = attempts
            .Where(a => a != null && !string.IsNullOrWhiteSpace(a.UserId))
            .ToList();

        if (list.Count == 0)
            return;

        await EnsureInviteAttemptsDatabaseAsync(groupId);
        var dbPath = GetInviteAttemptsDbPath(groupId);

        await using var connection = new SqliteConnection($"Data Source={dbPath}");
        await connection.OpenAsync();
        await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync();

        var total = list.Count;
        var i = 0;

        foreach (var attempt in list)
        {
            i++;
            var nowStr = DateTime.UtcNow.ToString("o");
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
INSERT INTO InviteAttempts
    (UserId, DisplayName, FirstAttemptAtUtc, LastAttemptAtUtc, AttemptCount, LastSuccess, LastErrorMessage)
VALUES
    ($userId, $displayName, $nowUtc, $nowUtc, 1, $lastSuccess, $lastErrorMessage)
ON CONFLICT(UserId) DO UPDATE SET
    DisplayName = COALESCE(excluded.DisplayName, InviteAttempts.DisplayName),
    LastAttemptAtUtc = excluded.LastAttemptAtUtc,
    AttemptCount = InviteAttempts.AttemptCount + 1,
    LastSuccess = excluded.LastSuccess,
    LastErrorMessage = excluded.LastErrorMessage;
";
            cmd.Parameters.AddWithValue("$userId", attempt.UserId);
            cmd.Parameters.AddWithValue("$displayName", (object?)attempt.DisplayName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$nowUtc", nowStr);
            cmd.Parameters.AddWithValue("$lastSuccess", attempt.Success ? 1 : 0);
            cmd.Parameters.AddWithValue("$lastErrorMessage", (object?)attempt.ErrorMessage ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync();

            if (progress != null && (i == 1 || i == total || i % 100 == 0))
                progress(i, total);
        }

        await tx.CommitAsync();
    }

    public async Task AppendInviteTrackingAsync(
        string groupId,
        IEnumerable<InviteAttemptRecord> invitedUsers,
        IEnumerable<InviteAttemptRecord> alreadyInGroupUsers)
    {
        var merged = new List<InviteAttemptRecord>();

        if (invitedUsers != null)
        {
            merged.AddRange(invitedUsers
                .Where(u => u != null && !string.IsNullOrWhiteSpace(u.UserId))
                .Select(u => new InviteAttemptRecord
                {
                    UserId = u.UserId,
                    DisplayName = u.DisplayName,
                    Success = true,
                    ErrorMessage = null
                }));
        }

        if (alreadyInGroupUsers != null)
        {
            merged.AddRange(alreadyInGroupUsers
                .Where(u => u != null && !string.IsNullOrWhiteSpace(u.UserId))
                .Select(u => new InviteAttemptRecord
                {
                    UserId = u.UserId,
                    DisplayName = u.DisplayName,
                    Success = false,
                    ErrorMessage = "Skipped: user already in group"
                }));
        }

        await SaveInviteAttemptsAsync(groupId, merged);
    }

    public async Task<HashSet<string>> GetInviteAttemptedUserIdsAsync(string groupId)
    {
        await InitializeAsync();

        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(groupId))
            return result;

        await EnsureInviteAttemptsDatabaseAsync(groupId);
        var dbPath = GetInviteAttemptsDbPath(groupId);

        await using var connection = new SqliteConnection($"Data Source={dbPath}");
        await connection.OpenAsync();

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
SELECT UserId
FROM InviteAttempts;
";

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (!reader.IsDBNull(0))
            {
                var userId = reader.GetString(0);
                if (!string.IsNullOrWhiteSpace(userId))
                    result.Add(userId);
            }
        }

        return result;
    }

    public async Task<bool> IsUserAlreadyInGroupCacheAsync(string groupId, string userId)
    {
        if (string.IsNullOrWhiteSpace(groupId) || string.IsNullOrWhiteSpace(userId))
            return false;

        await EnsureInviteAttemptsDatabaseAsync(groupId);
        var dbPath = GetInviteAttemptsDbPath(groupId);
        await using var connection = new SqliteConnection($"Data Source={dbPath}");
        await connection.OpenAsync();

        // Check GroupMembers table (populated by SaveGroupMembersAsync / Load Members to DB)
        await using var cmd1 = connection.CreateCommand();
        cmd1.CommandText = "SELECT COUNT(1) FROM GroupMembers WHERE UserId = $userId;";
        cmd1.Parameters.AddWithValue("$userId", userId);
        if (Convert.ToInt32(await cmd1.ExecuteScalarAsync()) > 0) return true;

        // Check InviteAttempts flagged as 'already in group'
        await using var cmd2 = connection.CreateCommand();
        cmd2.CommandText = @"
SELECT COUNT(1) FROM InviteAttempts
WHERE UserId = $userId
  AND LastSuccess = 0
  AND LastErrorMessage LIKE '%already in group%';
";
        cmd2.Parameters.AddWithValue("$userId", userId);
        return Convert.ToInt32(await cmd2.ExecuteScalarAsync()) > 0;
    }

    public async Task<int> GetTotalInvitedMembersAsync(string groupId)
    {
        await InitializeAsync();

        if (string.IsNullOrWhiteSpace(groupId))
            return 0;

        await EnsureInviteAttemptsDatabaseAsync(groupId);
        var dbPath = GetInviteAttemptsDbPath(groupId);
        await using var connection = new SqliteConnection($"Data Source={dbPath}");
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(1) FROM GroupInviteSent;";
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    public async Task<bool> SaveGroupInviteSentAsync(string groupId, string userId, string? displayName, DateTime invitedAtUtc)
    {
        await InitializeAsync();

        if (string.IsNullOrWhiteSpace(groupId) || string.IsNullOrWhiteSpace(userId))
            return false;

        await EnsureInviteAttemptsDatabaseAsync(groupId);
        var dbPath = GetInviteAttemptsDbPath(groupId);
        await using var connection = new SqliteConnection($"Data Source={dbPath}");
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
INSERT OR IGNORE INTO GroupInviteSent (UserId, DisplayName, InvitedAt)
VALUES ($userId, $displayName, $invitedAt);
";
        cmd.Parameters.AddWithValue("$userId", userId);
        cmd.Parameters.AddWithValue("$displayName", (object?)displayName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$invitedAt", invitedAtUtc.ToString("o"));
        var rows = await cmd.ExecuteNonQueryAsync();
        return rows > 0;
    }

    public async Task<int> CleanupInviteAttemptsAsync(DateTime cutoffUtc)
    {
        await InitializeAsync();

        var cutoffStr = cutoffUtc.ToUniversalTime().ToString("o");
        var totalAffected = 0;

        if (!Directory.Exists(_inviteAttemptsDirPath))
            return 0;

        var dbFiles = Directory.GetFiles(_inviteAttemptsDirPath, "*.db");
        foreach (var dbPath in dbFiles)
        {
            await using var connection = new SqliteConnection($"Data Source={dbPath}");
            await connection.OpenAsync();

            await using var cmd = connection.CreateCommand();
            cmd.CommandText = @"
DELETE FROM InviteAttempts
WHERE LastAttemptAtUtc < $cutoffUtc;
";
            cmd.Parameters.AddWithValue("$cutoffUtc", cutoffStr);

            var affected = await cmd.ExecuteNonQueryAsync();
            totalAffected += affected;
        }

        if (totalAffected > 0)
            LoggingService.Debug("DB", $"Cleaned up {totalAffected} expired InviteAttempts record(s)");

        return totalAffected;
    }

    #endregion

    #region Group Members

    public async Task<List<GroupMemberEntity>> GetGroupMembersAsync(string groupId)
    {
        if (string.IsNullOrWhiteSpace(groupId)) return [];
        await EnsureInviteAttemptsDatabaseAsync(groupId);
        var dbPath = GetInviteAttemptsDbPath(groupId);
        await using var connection = new SqliteConnection($"Data Source={dbPath}");
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT UserId, DisplayName, ThumbnailUrl, RoleId, RoleName, HasBadge, LastUpdated FROM GroupMembers ORDER BY DisplayName;";
        var results = new List<GroupMemberEntity>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            results.Add(new GroupMemberEntity
            {
                GroupId = groupId,
                UserId = reader.GetString(0),
                DisplayName = reader.IsDBNull(1) ? null : reader.GetString(1),
                ThumbnailUrl = reader.IsDBNull(2) ? null : reader.GetString(2),
                RoleId = reader.IsDBNull(3) ? null : reader.GetString(3),
                RoleName = reader.IsDBNull(4) ? null : reader.GetString(4),
                HasBadge = reader.GetInt32(5) != 0,
                LastUpdated = DateTime.Parse(reader.GetString(6))
            });
        }
        return results;
    }

    public async Task<GroupMemberEntity?> GetGroupMemberAsync(string groupId, string userId)
    {
        if (string.IsNullOrWhiteSpace(groupId) || string.IsNullOrWhiteSpace(userId)) return null;
        await EnsureInviteAttemptsDatabaseAsync(groupId);
        var dbPath = GetInviteAttemptsDbPath(groupId);
        await using var connection = new SqliteConnection($"Data Source={dbPath}");
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT UserId, DisplayName, ThumbnailUrl, RoleId, RoleName, HasBadge, LastUpdated FROM GroupMembers WHERE UserId = $userId;";
        cmd.Parameters.AddWithValue("$userId", userId);
        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return null;
        return new GroupMemberEntity
        {
            GroupId = groupId,
            UserId = reader.GetString(0),
            DisplayName = reader.IsDBNull(1) ? null : reader.GetString(1),
            ThumbnailUrl = reader.IsDBNull(2) ? null : reader.GetString(2),
            RoleId = reader.IsDBNull(3) ? null : reader.GetString(3),
            RoleName = reader.IsDBNull(4) ? null : reader.GetString(4),
            HasBadge = reader.GetInt32(5) != 0,
            LastUpdated = DateTime.Parse(reader.GetString(6))
        };
    }

    public async Task SaveGroupMemberAsync(GroupMemberEntity member)
    {
        if (string.IsNullOrWhiteSpace(member.GroupId) || string.IsNullOrWhiteSpace(member.UserId)) return;
        await EnsureInviteAttemptsDatabaseAsync(member.GroupId);
        var dbPath = GetInviteAttemptsDbPath(member.GroupId);
        await using var connection = new SqliteConnection($"Data Source={dbPath}");
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
INSERT INTO GroupMembers (UserId, DisplayName, ThumbnailUrl, RoleId, RoleName, HasBadge, LastUpdated)
VALUES ($userId, $displayName, $thumbnailUrl, $roleId, $roleName, $hasBadge, $lastUpdated)
ON CONFLICT(UserId) DO UPDATE SET
    DisplayName = excluded.DisplayName,
    ThumbnailUrl = excluded.ThumbnailUrl,
    RoleId = excluded.RoleId,
    RoleName = excluded.RoleName,
    HasBadge = excluded.HasBadge,
    LastUpdated = excluded.LastUpdated;
";
        cmd.Parameters.AddWithValue("$userId", member.UserId);
        cmd.Parameters.AddWithValue("$displayName", (object?)member.DisplayName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$thumbnailUrl", (object?)member.ThumbnailUrl ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$roleId", (object?)member.RoleId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$roleName", (object?)member.RoleName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$hasBadge", member.HasBadge ? 1 : 0);
        cmd.Parameters.AddWithValue("$lastUpdated", DateTime.UtcNow.ToString("o"));
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task SaveGroupMembersAsync(IEnumerable<GroupMemberEntity> members)
    {
        var list = members?.Where(m => m != null && !string.IsNullOrWhiteSpace(m.UserId)).ToList();
        if (list == null || list.Count == 0) return;
        // All must have same GroupId for per-group DB routing
        var groupId = list[0].GroupId;
        if (string.IsNullOrWhiteSpace(groupId)) return;
        await EnsureInviteAttemptsDatabaseAsync(groupId);
        var dbPath = GetInviteAttemptsDbPath(groupId);
        await using var connection = new SqliteConnection($"Data Source={dbPath}");
        await connection.OpenAsync();
        await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync();
        foreach (var member in list)
        {
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
INSERT INTO GroupMembers (UserId, DisplayName, ThumbnailUrl, RoleId, RoleName, HasBadge, LastUpdated)
VALUES ($userId, $displayName, $thumbnailUrl, $roleId, $roleName, $hasBadge, $lastUpdated)
ON CONFLICT(UserId) DO UPDATE SET
    DisplayName = excluded.DisplayName,
    ThumbnailUrl = excluded.ThumbnailUrl,
    RoleId = excluded.RoleId,
    RoleName = excluded.RoleName,
    HasBadge = excluded.HasBadge,
    LastUpdated = excluded.LastUpdated;
";
            cmd.Parameters.AddWithValue("$userId", member.UserId);
            cmd.Parameters.AddWithValue("$displayName", (object?)member.DisplayName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$thumbnailUrl", (object?)member.ThumbnailUrl ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$roleId", (object?)member.RoleId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$roleName", (object?)member.RoleName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$hasBadge", member.HasBadge ? 1 : 0);
            cmd.Parameters.AddWithValue("$lastUpdated", DateTime.UtcNow.ToString("o"));
            await cmd.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
    }

    #endregion

    #region Users

    public async Task<UserEntity?> GetUserAsync(string userId)
    {
        using var context = new AppDbContext();
        return await context.Users.FirstOrDefaultAsync(u => u.UserId == userId);
    }

    public async Task SaveUserAsync(UserEntity user)
    {
        using var context = new AppDbContext();

        var existing = await context.Users.FirstOrDefaultAsync(u => u.UserId == user.UserId);

        if (existing != null)
        {
            existing.DisplayName = user.DisplayName;
            existing.ThumbnailUrl = user.ThumbnailUrl;
            existing.Status = user.Status;
            existing.StatusDescription = user.StatusDescription;
            existing.Bio = user.Bio;
            existing.IsPlus = user.IsPlus;
            existing.RawData = user.RawData;
            existing.LastUpdated = DateTime.UtcNow;
        }
        else
        {
            user.LastUpdated = DateTime.UtcNow;
            context.Users.Add(user);
        }

        await context.SaveChangesAsync();
    }

    #endregion

    #region Secure Storage

    public async Task SaveSecureAsync(string key, string value, DateTime? expiresAt = null)
    {
        using var context = new AppDbContext();

        // Encrypt using DPAPI
        var plainBytes = Encoding.UTF8.GetBytes(value);
        var encryptedBytes = ProtectedData.Protect(plainBytes, null, DataProtectionScope.CurrentUser);

        var existing = await context.CachedSessions.FirstOrDefaultAsync(s => s.Key == key);

        if (existing != null)
        {
            existing.EncryptedValue = encryptedBytes;
            existing.ExpiresAt = expiresAt;
            existing.CreatedAt = DateTime.UtcNow;
        }
        else
        {
            context.CachedSessions.Add(new CachedSessionEntity
            {
                Key = key,
                EncryptedValue = encryptedBytes,
                ExpiresAt = expiresAt,
                CreatedAt = DateTime.UtcNow
            });
        }

        await context.SaveChangesAsync();
        LoggingService.Debug("DB", $"Saved encrypted secure data for key: {key}");
    }

    public async Task<string?> GetSecureAsync(string key)
    {
        using var context = new AppDbContext();

        var session = await context.CachedSessions.FirstOrDefaultAsync(s => s.Key == key);

        if (session == null)
            return null;

        // Check expiration
        if (session.ExpiresAt.HasValue && session.ExpiresAt.Value < DateTime.UtcNow)
        {
            context.CachedSessions.Remove(session);
            await context.SaveChangesAsync();
            return null;
        }

        try
        {
            var decryptedBytes = ProtectedData.Unprotect(session.EncryptedValue, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(decryptedBytes);
        }
        catch (Exception ex)
        {
            LoggingService.Error("DB", ex, $"Failed to decrypt secure data for key '{key}'");
            return null;
        }
    }

    public async Task DeleteSecureAsync(string key)
    {
        using var context = new AppDbContext();

        var session = await context.CachedSessions.FirstOrDefaultAsync(s => s.Key == key);
        if (session != null)
        {
            context.CachedSessions.Remove(session);
            await context.SaveChangesAsync();
        }
    }

    public async Task ClearAllSecureAsync()
    {
        using var context = new AppDbContext();
        context.CachedSessions.RemoveRange(context.CachedSessions);
        await context.SaveChangesAsync();
        LoggingService.Info("DB", "All secure session data cleared from the database");
    }

    #endregion

    #region App Settings

    public async Task SaveSettingAsync(string key, string value)
    {
        using var context = new AppDbContext();

        var existing = await context.AppSettings.FirstOrDefaultAsync(s => s.Key == key);

        if (existing != null)
        {
            existing.Value = value;
            existing.LastUpdated = DateTime.UtcNow;
        }
        else
        {
            context.AppSettings.Add(new AppSettingEntity
            {
                Key = key,
                Value = value,
                LastUpdated = DateTime.UtcNow
            });
        }

        await context.SaveChangesAsync();
    }

    public async Task<string?> GetSettingAsync(string key)
    {
        using var context = new AppDbContext();
        var setting = await context.AppSettings.FirstOrDefaultAsync(s => s.Key == key);
        return setting?.Value;
    }

    public async Task<T?> GetSettingAsync<T>(string key) where T : class
    {
        var value = await GetSettingAsync(key);
        if (string.IsNullOrEmpty(value))
            return null;

        try
        {
            return JsonSerializer.Deserialize<T>(value);
        }
        catch
        {
            return null;
        }
    }

    public async Task SaveSettingAsync<T>(string key, T value) where T : class
    {
        var json = JsonSerializer.Serialize(value);
        await SaveSettingAsync(key, json);
    }

    #endregion
}
