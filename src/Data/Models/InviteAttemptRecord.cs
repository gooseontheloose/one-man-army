namespace VRCGroupTools.Data.Models;

public class InviteAttemptRecord
{
    public string UserId { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
}
