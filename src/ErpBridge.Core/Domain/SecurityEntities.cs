namespace ErpBridge.Core.Domain;

public enum UserRole { Viewer, Operator, Admin }

public class AppUser
{
    public int Id { get; set; }
    public string Username { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public UserRole Role { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime? LastLoginAt { get; set; }
}

/// <summary>Append-only record of who did what. Nothing in the application updates or deletes these rows.</summary>
public class AuditEntry
{
    public long Id { get; set; }
    public DateTime Timestamp { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public string? EntityId { get; set; }
    public string? Details { get; set; }
    public string? IpAddress { get; set; }
}

public static class AuditActions
{
    public const string LoginSucceeded = "Login.Succeeded";
    public const string LoginFailed = "Login.Failed";
    public const string DeadLetterReplay = "DeadLetter.Replay";
    public const string DeadLetterResolve = "DeadLetter.Resolve";
    public const string ReconciliationRun = "Reconciliation.Run";
    public const string ReconciliationExport = "Reconciliation.Export";
    public const string SyncChannelPause = "SyncChannel.Pause";
    public const string SyncChannelResume = "SyncChannel.Resume";
    public const string UserRoleChange = "User.RoleChange";
}
