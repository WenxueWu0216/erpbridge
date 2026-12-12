using ErpBridge.Core.Common;
using ErpBridge.Core.Data;
using ErpBridge.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpBridge.Core.Sync;

public sealed record ReplayRequestResult(int Requested, int Queued, IReadOnlyList<long> Skipped);

/// <summary>Operator actions on the dead-letter queue. Every action is audited in the same transaction.</summary>
public sealed class DeadLetterService
{
    private readonly IDbContextFactory<ErpDbContext> _factory;
    private readonly TimeProvider _time;

    public DeadLetterService(IDbContextFactory<ErpDbContext> factory, TimeProvider time)
    {
        _factory = factory;
        _time = time;
    }

    public async Task<ReplayRequestResult> ReplayAsync(IReadOnlyCollection<long> ids, Actor actor, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var idList = ids.Distinct().ToList();
        var letters = await db.DeadLetters.Where(d => idList.Contains(d.Id)).ToListAsync(ct).ConfigureAwait(false);
        return await QueueReplayAsync(db, idList, letters, actor, ct).ConfigureAwait(false);
    }

    /// <summary>Replays every open dead letter, optionally for one system: the "partner is back up" button.</summary>
    public async Task<ReplayRequestResult> ReplayAllOpenAsync(ExternalSystem? system, Actor actor, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var query = db.DeadLetters.Where(d => d.Status == DeadLetterStatus.Open);
        if (system is not null) query = query.Where(d => d.System == system);
        var letters = await query.ToListAsync(ct).ConfigureAwait(false);
        return await QueueReplayAsync(db, letters.Select(l => l.Id).ToList(), letters, actor, ct).ConfigureAwait(false);
    }

    public async Task<bool> ResolveAsync(long id, string note, Actor actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(note)) throw new ArgumentException("A resolution note is required.", nameof(note));

        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var dl = await db.DeadLetters.FirstOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (dl is null || dl.Status != DeadLetterStatus.Open) return false;

        var now = _time.GetUtcNow().UtcDateTime;
        dl.Status = DeadLetterStatus.Resolved;
        dl.ResolvedAt = now;
        dl.ResolvedBy = actor.Username;
        dl.ResolutionNote = note.Length <= 500 ? note : note[..500];
        dl.UpdatedAt = now;
        Audit.Add(db, actor, AuditActions.DeadLetterResolve, nameof(DeadLetter), id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Json.Serialize(new { dl.System, dl.EntityKey, note }), now);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    private async Task<ReplayRequestResult> QueueReplayAsync(ErpDbContext db, IReadOnlyList<long> requested, List<DeadLetter> letters, Actor actor, CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var replayable = letters.Where(l => l.Status == DeadLetterStatus.Open).ToList();
        var skipped = requested.Except(replayable.Select(l => l.Id)).ToList();

        var outboxIds = replayable.Where(l => l.OutboxMessageId is not null).Select(l => l.OutboxMessageId!.Value).ToList();
        var outbox = outboxIds.Count == 0
            ? new Dictionary<Guid, OutboxMessage>()
            : await db.OutboxMessages.Where(m => outboxIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, ct).ConfigureAwait(false);

        foreach (var dl in replayable)
        {
            if (dl.Direction == SyncDirection.Outbound && dl.OutboxMessageId is Guid outboxId && outbox.TryGetValue(outboxId, out var message))
            {
                // Same message, same idempotency key: if the partner did get it last time, it will not be duplicated.
                message.Status = OutboxStatus.Pending;
                message.Attempts = 0;
                message.NextAttemptAt = now;
                message.LockedUntil = null;
                message.DeadLetterId = dl.Id;
            }

            dl.Status = DeadLetterStatus.Replaying;
            dl.ReplayCount++;
            dl.LastReplayedAt = now;
            dl.LastReplayedBy = actor.Username;
            dl.UpdatedAt = now;

            Audit.Add(db, actor, AuditActions.DeadLetterReplay, nameof(DeadLetter), dl.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Json.Serialize(new { dl.System, dl.Direction, dl.EntityKey, dl.ReplayCount }), now);
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new ReplayRequestResult(requested.Count, replayable.Count, skipped);
    }
}
