using System.ComponentModel.DataAnnotations;

namespace VRCGroupTools.Data.Models;

public class AuditLogEntity
{
    public int Id { get; set; }

    [Required]
    [MaxLength(100)]
    public string AuditLogId { get; set; } = string.Empty;

    [Required]
    [MaxLength(100)]
    public string GroupId { get; set; } = string.Empty;

    [Required]
    [MaxLength(100)]
    public string EventType { get; set; } = string.Empty;

    [MaxLength(500)]
    public string Description { get; set; } = string.Empty;

    [MaxLength(100)]
    public string? ActorId { get; set; }

    [MaxLength(200)]
    public string? ActorName { get; set; }

    [MaxLength(100)]
    public string? TargetId { get; set; }

    [MaxLength(200)]
    public string? TargetName { get; set; }

    public DateTime CreatedAt { get; set; }

    public string? RawData { get; set; }

    [MaxLength(200)]
    public string? InstanceId { get; set; }

    [MaxLength(300)]
    public string? WorldName { get; set; }

    public DateTime InsertedAt { get; set; } = DateTime.UtcNow;

    public DateTime? DiscordSentAt { get; set; }
}

public class GroupMemberEntity
{
    public int Id { get; set; }

    [Required]
    [MaxLength(100)]
    public string GroupId { get; set; } = string.Empty;

    [Required]
    [MaxLength(100)]
    public string UserId { get; set; } = string.Empty;

    [MaxLength(200)]
    public string? DisplayName { get; set; }

    [MaxLength(500)]
    public string? ThumbnailUrl { get; set; }

    [MaxLength(100)]
    public string? RoleId { get; set; }

    [MaxLength(200)]
    public string? RoleName { get; set; }

    public DateTime JoinedAt { get; set; }

    public bool HasBadge { get; set; }

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}

public class UserEntity
{
    public int Id { get; set; }

    [Required]
    [MaxLength(100)]
    public string UserId { get; set; } = string.Empty;

    [MaxLength(200)]
    public string DisplayName { get; set; } = string.Empty;

    [MaxLength(500)]
    public string? ThumbnailUrl { get; set; }

    [MaxLength(100)]
    public string? CurrentAvatarThumbnailImageUrl { get; set; }

    [MaxLength(100)]
    public string? Status { get; set; }

    [MaxLength(500)]
    public string? StatusDescription { get; set; }

    [MaxLength(500)]
    public string? Bio { get; set; }

    public bool IsPlus { get; set; }

    public string? RawData { get; set; }

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}

public class CachedSessionEntity
{
    public int Id { get; set; }

    [Required]
    [MaxLength(100)]
    public string Key { get; set; } = string.Empty;

    public byte[] EncryptedValue { get; set; } = [];

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? ExpiresAt { get; set; }
}

public class AppSettingEntity
{
    public int Id { get; set; }

    [Required]
    [MaxLength(100)]
    public string Key { get; set; } = string.Empty;

    public string Value { get; set; } = string.Empty;

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}
