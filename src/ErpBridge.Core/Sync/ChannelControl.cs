using ErpBridge.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace ErpBridge.Core.Sync;

/// <summary>Lets an admin pause a channel (for example while a partner system is under maintenance).</summary>
public sealed class ChannelControl
{
    private readonly IDbContextFactory<ErpDbContext> _factory;

    public ChannelControl(IDbContextFactory<ErpDbContext> factory) => _factory = factory;

    public async Task<HashSet<string>> GetPausedAsync(CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var paused = await db.ChannelStates.AsNoTracking().Where(c => c.IsPaused).Select(c => c.Channel).ToListAsync(ct).ConfigureAwait(false);
        return paused.ToHashSet(StringComparer.Ordinal);
    }
}
