using ErpBridge.Core.Data;
using ErpBridge.Core.Domain;

namespace ErpBridge.Core.Sync;

/// <summary>Who is acting, for the audit trail.</summary>
public sealed record Actor(string Username, string? IpAddress = null)
{
    public static readonly Actor System = new("system");
}

public static class Audit
{
    /// <summary>
    /// Adds an audit row to the context. Callers save it in the same SaveChanges as the change it describes,
    /// so the change and its audit record commit or roll back together.
    /// </summary>
    public static void Add(ErpDbContext db, Actor actor, string action, string entityType, string? entityId, string? details, DateTime now)
    {
        db.AuditLog.Add(new AuditEntry
        {
            Timestamp = now,
            Username = actor.Username,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            Details = details is null ? null : details.Length <= 2000 ? details : details[..2000],
            IpAddress = actor.IpAddress
        });
    }
}
