using Microsoft.EntityFrameworkCore;

namespace ErpBridge.Core.Data;

/// <summary>Tells provider-specific errors apart without Core referencing a provider.</summary>
public interface IDbErrorClassifier
{
    bool IsUniqueViolation(DbUpdateException exception);
}
