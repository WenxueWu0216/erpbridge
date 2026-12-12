using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ErpBridge.Core.Common;
using ErpBridge.Core.Data;
using ErpBridge.Core.Domain;
using ErpBridge.Core.Sync;
using ErpBridge.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ErpBridge.LoadTest;

public static class Program
{
    public static readonly JsonSerializerOptions Json = CreateJson();

    private static JsonSerializerOptions CreateJson()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        o.Converters.Add(new JsonStringEnumConverter());
        return o;
    }

    public static async Task<int> Main(string[] args)
    {
        var options = LoadTestOptions.Parse(args);
        using var runner = new LoadTestRunner(options);
        var report = await runner.RunAsync();
        Directory.CreateDirectory(options.OutputDirectory);
        var stamp = report.StartedAt.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);
        var json = Path.Combine(options.OutputDirectory, $"load-test-{stamp}.json");
        var md = Path.Combine(options.OutputDirectory, $"load-test-{stamp}.md");
        await File.WriteAllTextAsync(json, JsonSerializer.Serialize(report, Json));
        await File.WriteAllTextAsync(md, ReportWriter.ToMarkdown(report));
        Console.WriteLine($"Wrote {md} and {json}");
        return 0;
    }
}

public sealed record LatencyStats(int Count, double? P50Ms, double? P95Ms, double? P99Ms, double? MaxMs)
{
    public static LatencyStats From(IReadOnlyCollection<double> values)
    {
        var s = Percentiles.Summary(values);
        return new LatencyStats(values.Count, s.P50, s.P95, s.P99, s.Max);
    }
}

public sealed record MismatchKey(string System, string Key, string Type);

public sealed record DeadLetterGroup(string System, string Reason, int Created, int Recovered, int Superseded, int StillOpen);

public sealed class LoadTestReport
{
    public DateTime StartedAt { get; set; }
    public DateTime FinishedAt { get; set; }
    public string Environment { get; set; } = "";
    public string DatabaseProvider { get; set; } = "";
    public string DatabaseVersion { get; set; } = "";
    public LoadTestOptions Options { get; set; } = new();
    public double GenerationSeconds { get; set; }
    public double DrainSecondsAfterGeneration { get; set; }
    public double ReplayDrainSeconds { get; set; }

    public int OrdersGenerated { get; set; }
    public int OrdersImported { get; set; }
    public int OrdersCompleted { get; set; }
    public int ShipmentsDelivered { get; set; }
    public int InvoicesPosted { get; set; }

    public Dictionary<string, Dictionary<string, long>> MockStats { get; set; } = new();
    public long RequestsToPartners { get; set; }
    public long RequestFaultsInjected { get; set; }
    public long ItemFaultsInjected { get; set; }

    public int InboundDuplicatesPrevented { get; set; }
    public long OutboundDuplicatesPrevented { get; set; }
    public int DuplicateRecordsInPartnersBeforeTamper { get; set; }
    public int DuplicateOrdersInErp { get; set; }
    public int RetryAttempts { get; set; }

    public int DeadLettersCreated { get; set; }
    public int DeadLettersReplayed { get; set; }
    public int DeadLettersRecoveredByReplay { get; set; }
    public int DeadLettersSuperseded { get; set; }
    public int DeadLettersStillOpen { get; set; }
    public List<DeadLetterGroup> DeadLettersByGroup { get; set; } = new();
    public List<string> StillOpenErrors { get; set; } = new();

    public LatencyStats EndToEndAll { get; set; } = null!;
    public LatencyStats EndToEndNormalPath { get; set; } = null!;
    public LatencyStats EndToEndAfterDeadLetter { get; set; } = null!;
    public LatencyStats InboundImport { get; set; } = null!;
    public LatencyStats OutboundShipping { get; set; } = null!;
    public LatencyStats OutboundAccounting { get; set; } = null!;

    public int InjectedByTamper { get; set; }
    public int OrganicGaps { get; set; }
    public List<MismatchKey> OrganicGapList { get; set; } = new();
    public int ExpectedMismatches { get; set; }
    public int MismatchesFound { get; set; }
    public int MismatchesMatched { get; set; }
    public List<MismatchKey> Missed { get; set; } = new();
    public List<MismatchKey> Unexpected { get; set; } = new();
    public Dictionary<string, int> FoundByType { get; set; } = new();
    public Dictionary<string, int> ExpectedByType { get; set; } = new();
    public List<int> ReconciliationRunIds { get; set; } = new();
    public double ReconciliationSeconds { get; set; }
}

public sealed class LoadTestRunner : IDisposable
{
    public void Dispose()
    {
        _store.Dispose();
        _shipping.Dispose();
        _accounting.Dispose();
        _api.Dispose();
    }

    private readonly LoadTestOptions _o;
    private readonly MockAdmin _store;
    private readonly MockAdmin _shipping;
    private readonly MockAdmin _accounting;
    private readonly ApiClient _api;
    private readonly DbContextOptions<ErpDbContext> _db;

    public LoadTestRunner(LoadTestOptions options)
    {
        _o = options;
        _store = new MockAdmin("store", options.StoreUrl);
        _shipping = new MockAdmin("shipping", options.ShippingUrl);
        _accounting = new MockAdmin("accounting", options.AccountingUrl);
        _api = new ApiClient(options.ApiUrl);
        _db = DatabaseRegistration.BuildOptions(new DatabaseOptions { Provider = options.Provider, ConnectionString = options.ConnectionString });
    }

    private ErpDbContext Db() => new(_db);

    private static void Log(string message) => Console.WriteLine($"[{DateTime.UtcNow:HH:mm:ss}] {message}");

    public async Task<LoadTestReport> RunAsync()
    {
        var report = new LoadTestReport { Options = _o, Environment = _o.Environment, DatabaseProvider = _o.Provider.ToString() };

        for (var i = 0; !await _api.HealthyAsync(); i++)
        {
            if (i > 60) throw new InvalidOperationException("API is not healthy.");
            await Task.Delay(2000);
        }
        await _api.LoginAsync(_o.OperatorUser, _o.OperatorPassword);

        await using (var db = Db())
        {
            if (await db.Orders.AnyAsync())
                throw new InvalidOperationException("The ERP already has orders. Start from a fresh stack (docker compose down -v) so the numbers mean something.");
            report.DatabaseVersion = (await db.Database.SqlQueryRaw<string>(_o.Provider == DatabaseProvider.SqlServer
                ? "SELECT CAST(@@VERSION AS nvarchar(400)) AS [Value]" : "SELECT version() AS \"Value\"").ToListAsync()).First().Split('\n')[0].Trim();
        }

        foreach (var mock in new[] { _store, _shipping, _accounting }) await mock.ResetAsync();
        await _store.SetFaultsAsync(new { _o.TimeoutRate, _o.ErrorRate, _o.BadPayloadRate, _o.DuplicateRate, _o.TimeoutDelayMs });
        await _shipping.SetFaultsAsync(new { _o.TimeoutRate, _o.ErrorRate, _o.BadPayloadRate, _o.TimeoutDelayMs });
        await _accounting.SetFaultsAsync(new { _o.TimeoutRate, _o.ErrorRate, _o.BadPayloadRate, _o.TimeoutDelayMs });

        // 1. Generate orders at a steady rate; take accounting down part-way through.
        report.StartedAt = DateTime.UtcNow;
        var generated = new List<string>(_o.Orders);
        long lastSequence = 0;
        var outageTriggered = false;
        var sw = Stopwatch.StartNew();
        Log($"Generating {_o.Orders} orders at {_o.RatePerSecond}/s with {_o.TimeoutRate + _o.ErrorRate + _o.BadPayloadRate + _o.DuplicateRate:P0} injected failures");
        while (generated.Count < _o.Orders)
        {
            var due = Math.Min(_o.Orders, (int)(sw.Elapsed.TotalSeconds * _o.RatePerSecond));
            if (due > generated.Count)
            {
                var result = await _store.GenerateAsync(Math.Min(due - generated.Count, 1000));
                generated.AddRange(result.OrderIds);
                lastSequence = result.LastSequence;
            }
            else
            {
                await Task.Delay(20);
            }

            if (!outageTriggered && _o.OutageSeconds > 0 && generated.Count >= _o.Orders * _o.OutageAtFraction)
            {
                outageTriggered = true;
                await _accounting.OutageAsync(_o.OutageSeconds);
                Log($"Accounting outage started for {_o.OutageSeconds} s at order {generated.Count}");
            }
            if (generated.Count % 1000 == 0 && due > 0 && generated.Count == due) Log($"  generated {generated.Count}");
        }
        report.GenerationSeconds = sw.Elapsed.TotalSeconds;
        report.OrdersGenerated = generated.Count;

        // 2. Let the pipeline drain: every order pulled, nothing left pending in the outbox.
        sw.Restart();
        await DrainAsync(lastSequence, "after generation");
        report.DrainSecondsAfterGeneration = sw.Elapsed.TotalSeconds;

        // 3. "Partner is back": an operator replays every open dead letter.
        var replay = await _api.ReplayAllOpenAsync();
        report.DeadLettersReplayed = replay.Queued;
        Log($"Replayed {replay.Queued} dead letters");
        sw.Restart();
        await DrainAsync(lastSequence, "after replay");
        report.ReplayDrainSeconds = sw.Elapsed.TotalSeconds;

        await CollectSyncMetricsAsync(report, generated);

        // 4. Reconciliation: ground truth first (organic gaps + deliberate tampering), then let ERPBridge find them.
        var dates = Enumerable.Range(0, (DateTime.UtcNow.Date - report.StartedAt.Date).Days + 1)
            .Select(d => DateOnly.FromDateTime(report.StartedAt.Date.AddDays(d))).ToList();
        var expected = await OrganicGapsAsync(report, generated, dates);
        report.OrganicGaps = expected.Count;
        report.OrganicGapList = expected.ToList();

        var tamperDate = dates[0];
        var acc = await _accounting.TamperAsync(_o.TamperDeletes, _o.TamperDuplicates, _o.TamperAmounts, tamperDate);
        var shp = await _shipping.TamperAsync(_o.TamperDeletes, _o.TamperDuplicates, 0, tamperDate);
        foreach (var k in acc.Deleted) expected.Add(new MismatchKey("Accounting", k, "MissingInExternal"));
        foreach (var k in acc.Duplicated) expected.Add(new MismatchKey("Accounting", k, "Duplicate"));
        foreach (var c in acc.AmountChanged) expected.Add(new MismatchKey("Accounting", c.Key, "AmountMismatch"));
        foreach (var k in shp.Deleted) expected.Add(new MismatchKey("Shipping", k, "MissingInExternal"));
        foreach (var k in shp.Duplicated) expected.Add(new MismatchKey("Shipping", k, "Duplicate"));
        report.InjectedByTamper = acc.Deleted.Count + acc.Duplicated.Count + acc.AmountChanged.Count + shp.Deleted.Count + shp.Duplicated.Count;

        sw.Restart();
        var found = new HashSet<MismatchKey>();
        foreach (var date in dates)
        {
            var run = await _api.ReconcileAsync(date);
            Log($"Reconciliation run {run.Id} for {date}: {run.Status}, {run.MismatchCount} mismatches");
            if (run.Status != "Completed") throw new InvalidOperationException($"Reconciliation failed: {run.Error}");
            report.ReconciliationRunIds.Add(run.Id);
            await using var db = Db();
            var rows = await db.ReconciliationMismatches.AsNoTracking().Where(m => m.RunId == run.Id)
                .Select(m => new { m.System, m.EntityKey, m.Type }).ToListAsync();
            foreach (var r in rows) found.Add(new MismatchKey(r.System.ToString(), r.EntityKey, r.Type.ToString()));
            await _api.CsvAsync(run.Id);
        }
        report.ReconciliationSeconds = sw.Elapsed.TotalSeconds;

        report.ExpectedMismatches = expected.Count;
        report.MismatchesFound = found.Count;
        report.MismatchesMatched = found.Intersect(expected).Count();
        report.Missed = expected.Except(found).OrderBy(k => k.System).ThenBy(k => k.Key).ToList();
        report.Unexpected = found.Except(expected).OrderBy(k => k.System).ThenBy(k => k.Key).ToList();
        report.FoundByType = found.GroupBy(k => k.Type).ToDictionary(g => g.Key, g => g.Count());
        report.ExpectedByType = expected.GroupBy(k => k.Type).ToDictionary(g => g.Key, g => g.Count());

        report.MockStats = new()
        {
            ["store"] = await _store.StatsAsync(),
            ["shipping"] = await _shipping.StatsAsync(),
            ["accounting"] = await _accounting.StatsAsync()
        };
        report.RequestsToPartners = report.MockStats.Values.Sum(s => s.GetValueOrDefault("requests"));
        report.RequestFaultsInjected = report.MockStats.Values.Sum(s =>
            s.GetValueOrDefault("faults.timeouts") + s.GetValueOrDefault("faults.errors500") + s.GetValueOrDefault("faults.outageRejections"));
        report.ItemFaultsInjected = report.MockStats.Values.Sum(s => s.GetValueOrDefault("faults.badPayloads") + s.GetValueOrDefault("faults.duplicates"));
        report.FinishedAt = DateTime.UtcNow;
        Log("Done");
        return report;
    }

    private async Task DrainAsync(long lastSequence, string phase)
    {
        var deadline = DateTime.UtcNow.AddMinutes(_o.DrainTimeoutMinutes);
        while (true)
        {
            await using var db = Db();
            var cp = await db.Checkpoints.AsNoTracking().FirstOrDefaultAsync(c => c.Name == StoreOrderImporter.CheckpointName);
            var cursor = cp is null ? 0 : long.Parse(cp.Value, CultureInfo.InvariantCulture);
            var pending = await db.OutboxMessages.CountAsync(m => m.Status == OutboxStatus.Pending);
            var replaying = await db.DeadLetters.CountAsync(d => d.Status == DeadLetterStatus.Replaying);
            var imported = await db.Orders.CountAsync();
            if (cursor >= lastSequence && pending == 0 && replaying == 0)
            {
                Log($"Drained {phase}: {imported} orders in ERP");
                return;
            }
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"Pipeline did not drain {phase} (pending {pending}, replaying {replaying}).");
            Log($"  draining {phase}: {imported} imported, {pending} outbox pending, {replaying} replaying, cursor {(cursor >= lastSequence ? "at end" : "behind")}");
            await Task.Delay(3000);
        }
    }

    private async Task CollectSyncMetricsAsync(LoadTestReport report, List<string> generated)
    {
        await using var db = Db();
        var since = report.StartedAt;

        var orders = await db.Orders.AsNoTracking().Where(o => o.OrderDate >= since)
            .Select(o => new { o.ExternalOrderId, o.OrderDate, o.CompletedAt }).ToListAsync();
        report.OrdersImported = orders.Count;
        report.DuplicateOrdersInErp = orders.Count - orders.Select(o => o.ExternalOrderId).Distinct().Count();
        report.OrdersCompleted = orders.Count(o => o.CompletedAt != null);
        report.ShipmentsDelivered = await db.Shipments.CountAsync(s => s.Order!.OrderDate >= since && s.Status == ShipmentStatus.Sent);
        report.InvoicesPosted = await db.Invoices.CountAsync(i => i.Order!.OrderDate >= since && i.Status == InvoiceStatus.Posted);

        report.InboundDuplicatesPrevented = await db.SyncLog.CountAsync(l => l.Timestamp >= since && l.Direction == SyncDirection.Inbound && l.Outcome == SyncOutcome.Duplicate);
        report.RetryAttempts = await db.SyncLog.CountAsync(l => l.Timestamp >= since && l.Outcome == SyncOutcome.Retry);
        var shippingStats = await _shipping.StatsAsync();
        var accountingStats = await _accounting.StatsAsync();
        report.OutboundDuplicatesPrevented = shippingStats.GetValueOrDefault("idempotency.replaysAnswered") + accountingStats.GetValueOrDefault("idempotency.replaysAnswered");

        var letters = await db.DeadLetters.AsNoTracking().Where(d => d.CreatedAt >= since).ToListAsync();
        report.DeadLettersCreated = letters.Count;
        report.DeadLettersRecoveredByReplay = letters.Count(d => d.Status == DeadLetterStatus.Recovered);
        report.DeadLettersSuperseded = letters.Count(d => d.Status == DeadLetterStatus.Resolved);
        report.DeadLettersStillOpen = letters.Count(d => d.Status == DeadLetterStatus.Open);
        report.DeadLettersByGroup = letters.GroupBy(d => (d.System, d.Reason)).OrderBy(g => g.Key.System).ThenBy(g => g.Key.Reason)
            .Select(g => new DeadLetterGroup(g.Key.System.ToString(), g.Key.Reason, g.Count(),
                g.Count(d => d.Status == DeadLetterStatus.Recovered), g.Count(d => d.Status == DeadLetterStatus.Resolved), g.Count(d => d.Status == DeadLetterStatus.Open)))
            .ToList();
        report.StillOpenErrors = letters.Where(d => d.Status == DeadLetterStatus.Open)
            .Select(d => $"{d.System} {d.EntityKey}: {d.Error}").Take(20).ToList();

        // Orders touched by a dead letter (inbound by order id, outbound by SHP-/INV- number) are reported separately.
        var affected = letters.Select(d => d.EntityKey.StartsWith("SHP-", StringComparison.Ordinal) || d.EntityKey.StartsWith("INV-", StringComparison.Ordinal)
            ? d.EntityKey[4..] : d.EntityKey).ToHashSet(StringComparer.Ordinal);
        var e2e = orders.Where(o => o.CompletedAt != null).Select(o => (o.ExternalOrderId, Ms: (o.CompletedAt!.Value - o.OrderDate).TotalMilliseconds)).ToList();
        report.EndToEndAll = LatencyStats.From(e2e.Select(x => x.Ms).ToList());
        report.EndToEndNormalPath = LatencyStats.From(e2e.Where(x => !affected.Contains(x.ExternalOrderId)).Select(x => x.Ms).ToList());
        report.EndToEndAfterDeadLetter = LatencyStats.From(e2e.Where(x => affected.Contains(x.ExternalOrderId)).Select(x => x.Ms).ToList());

        async Task<LatencyStats> Hop(SyncDirection direction, ExternalSystem system, string operation) => LatencyStats.From(
            (await db.SyncLog.AsNoTracking()
                .Where(l => l.Timestamp >= since && l.Direction == direction && l.System == system && l.Operation == operation && l.Outcome == SyncOutcome.Success && l.LatencyMs != null)
                .Select(l => l.LatencyMs!.Value).ToListAsync()).Select(v => (double)v).ToList());
        report.InboundImport = await Hop(SyncDirection.Inbound, ExternalSystem.Store, "ImportOrder");
        report.OutboundShipping = await Hop(SyncDirection.Outbound, ExternalSystem.Shipping, OutboxMessageTypes.CreateShipment);
        report.OutboundAccounting = await Hop(SyncDirection.Outbound, ExternalSystem.Accounting, OutboxMessageTypes.PostInvoice);
    }

    /// <summary>
    /// Differences that exist before any tampering, worked out independently of the reconciliation code:
    /// store orders the ERP never got, and ERP shipments/invoices the partner never got (unrecovered dead letters).
    /// </summary>
    private async Task<HashSet<MismatchKey>> OrganicGapsAsync(LoadTestReport report, List<string> generated, List<DateOnly> dates)
    {
        var gaps = new HashSet<MismatchKey>();
        await using var db = Db();
        var since = report.StartedAt;
        var inErp = (await db.Orders.AsNoTracking().Where(o => o.OrderDate >= since).Select(o => o.ExternalOrderId).ToListAsync()).ToHashSet(StringComparer.Ordinal);
        foreach (var id in generated.Where(id => !inErp.Contains(id))) gaps.Add(new MismatchKey("Store", id, "MissingInErp"));

        var erpShipments = await db.Shipments.AsNoTracking().Where(s => s.Order!.OrderDate >= since).Select(s => s.ShipmentNumber).ToListAsync();
        var erpInvoices = await db.Invoices.AsNoTracking().Where(i => i.Order!.OrderDate >= since).Select(i => new { i.InvoiceNumber, i.Amount }).ToListAsync();

        var partnerShipments = new List<ShipmentRow>();
        var partnerInvoices = new List<InvoiceRow>();
        foreach (var date in dates)
        {
            partnerShipments.AddRange(await _shipping.ListAllAsync<ShipmentRow>("/api/shipments", date));
            partnerInvoices.AddRange(await _accounting.ListAllAsync<InvoiceRow>("/api/invoices", date));
        }

        report.DuplicateRecordsInPartnersBeforeTamper =
            partnerShipments.Count - partnerShipments.Select(s => s.ShipmentNumber).Distinct().Count() +
            partnerInvoices.Count - partnerInvoices.Select(i => i.InvoiceNumber).Distinct().Count();

        var shipSet = partnerShipments.Select(s => s.ShipmentNumber).ToHashSet(StringComparer.Ordinal);
        foreach (var n in erpShipments.Where(n => !shipSet.Contains(n))) gaps.Add(new MismatchKey("Shipping", n, "MissingInExternal"));
        var invMap = partnerInvoices.GroupBy(i => i.InvoiceNumber).ToDictionary(g => g.Key, g => g.First().Amount, StringComparer.Ordinal);
        foreach (var i in erpInvoices)
        {
            if (!invMap.TryGetValue(i.InvoiceNumber, out var amount)) gaps.Add(new MismatchKey("Accounting", i.InvoiceNumber, "MissingInExternal"));
            else if (Math.Abs(amount - i.Amount) > 0.005m) gaps.Add(new MismatchKey("Accounting", i.InvoiceNumber, "AmountMismatch"));
        }
        return gaps;
    }
}

public static class ReportWriter
{
    private static string Ms(double? v) => v is null ? "n/a" : v < 1000 ? $"{v:0} ms" : $"{v / 1000:0.00} s";

    private static string Row(string name, LatencyStats s) => $"| {name} | {s.Count:N0} | {Ms(s.P50Ms)} | {Ms(s.P95Ms)} | {Ms(s.P99Ms)} | {Ms(s.MaxMs)} |";

    public static string ToMarkdown(LoadTestReport r)
    {
        var o = r.Options;
        var sb = new StringBuilder();
        sb.AppendLine($"# Load and fault test: {r.OrdersGenerated:N0} orders");
        sb.AppendLine();
        sb.AppendLine($"- Run: {r.StartedAt:yyyy-MM-dd HH:mm} to {r.FinishedAt:HH:mm} UTC");
        sb.AppendLine($"- Database: **{r.DatabaseProvider}** ({r.DatabaseVersion})");
        if (!string.IsNullOrWhiteSpace(r.Environment)) sb.AppendLine($"- Environment: {r.Environment}");
        sb.AppendLine($"- Load: {o.Orders:N0} orders at {o.RatePerSecond}/s (generation took {r.GenerationSeconds:0} s)");
        sb.AppendLine($"- Injected failure rates per request/item: timeout {o.TimeoutRate:P0}, HTTP 500 {o.ErrorRate:P0}, bad payload {o.BadPayloadRate:P0}, duplicate delivery {o.DuplicateRate:P0} (total {o.TimeoutRate + o.ErrorRate + o.BadPayloadRate + o.DuplicateRate:P0})");
        sb.AppendLine($"- Plus a {o.OutageSeconds} s full outage of the accounting system at {o.OutageAtFraction:P0} of the run");
        sb.AppendLine();
        sb.AppendLine("## Sync results");
        sb.AppendLine();
        sb.AppendLine("| Metric | Value |");
        sb.AppendLine("|---|---:|");
        sb.AppendLine($"| Orders generated in the store | {r.OrdersGenerated:N0} |");
        sb.AppendLine($"| Orders imported into the ERP | {r.OrdersImported:N0} |");
        sb.AppendLine($"| Orders fully synced (shipment + invoice confirmed) | {r.OrdersCompleted:N0} |");
        sb.AppendLine($"| Shipments delivered to carrier / invoices posted | {r.ShipmentsDelivered:N0} / {r.InvoicesPosted:N0} |");
        sb.AppendLine($"| Requests to partner systems / request-level faults injected | {r.RequestsToPartners:N0} / {r.RequestFaultsInjected:N0} |");
        sb.AppendLine($"| Item-level faults injected (bad payloads, duplicate deliveries) | {r.ItemFaultsInjected:N0} |");
        sb.AppendLine($"| Retry attempts logged | {r.RetryAttempts:N0} |");
        sb.AppendLine($"| Duplicates prevented, inbound (idempotency key) | {r.InboundDuplicatesPrevented:N0} |");
        sb.AppendLine($"| Duplicates prevented, outbound (partner answered a repeated Idempotency-Key) | {r.OutboundDuplicatesPrevented:N0} |");
        sb.AppendLine($"| Duplicate records that got through (ERP orders / partner records) | {r.DuplicateOrdersInErp:N0} / {r.DuplicateRecordsInPartnersBeforeTamper:N0} |");
        sb.AppendLine($"| Records that reached the dead-letter table | {r.DeadLettersCreated:N0} |");
        sb.AppendLine($"| Recovered by replay | {r.DeadLettersRecoveredByReplay:N0} of {r.DeadLettersReplayed:N0} replayed |");
        sb.AppendLine($"| Closed as superseded (a later good delivery arrived) | {r.DeadLettersSuperseded:N0} |");
        sb.AppendLine($"| Still open after replay | {r.DeadLettersStillOpen:N0} |");
        sb.AppendLine($"| Time to drain after the last order / after replay | {r.DrainSecondsAfterGeneration:0} s / {r.ReplayDrainSeconds:0} s |");
        sb.AppendLine();
        sb.AppendLine("### Dead letters by cause");
        sb.AppendLine();
        sb.AppendLine("| System | Reason | Created | Recovered by replay | Superseded | Still open |");
        sb.AppendLine("|---|---|---:|---:|---:|---:|");
        foreach (var g in r.DeadLettersByGroup) sb.AppendLine($"| {g.System} | {g.Reason} | {g.Created:N0} | {g.Recovered:N0} | {g.Superseded:N0} | {g.StillOpen:N0} |");
        if (r.StillOpenErrors.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Still open (first 20):");
            sb.AppendLine();
            foreach (var e in r.StillOpenErrors) sb.AppendLine($"- `{e}`");
        }
        sb.AppendLine();
        sb.AppendLine("## Latency");
        sb.AppendLine();
        sb.AppendLine("End to end = order placed in the store until both the shipment and the invoice are confirmed by the partner systems.");
        sb.AppendLine();
        sb.AppendLine("| Path | Orders / messages | p50 | p95 | p99 | max |");
        sb.AppendLine("|---|---:|---:|---:|---:|---:|");
        sb.AppendLine(Row("End to end, all completed orders", r.EndToEndAll));
        sb.AppendLine(Row("End to end, orders never dead-lettered", r.EndToEndNormalPath));
        sb.AppendLine(Row("End to end, orders recovered by replay", r.EndToEndAfterDeadLetter));
        sb.AppendLine(Row("Store order placed to ERP import", r.InboundImport));
        sb.AppendLine(Row("Outbox to carrier confirmed", r.OutboundShipping));
        sb.AppendLine(Row("Outbox to accounting confirmed", r.OutboundAccounting));
        sb.AppendLine();
        sb.AppendLine("## Reconciliation");
        sb.AppendLine();
        sb.AppendLine($"Injected before the run: {r.InjectedByTamper} deliberate changes in the partner systems (accounting: {o.TamperDeletes} deleted, {o.TamperDuplicates} duplicated, {o.TamperAmounts} amounts changed; shipping: {o.TamperDeletes} deleted, {o.TamperDuplicates} duplicated), plus {r.OrganicGaps} real gaps left by unrecovered failures (worked out independently from the raw data).");
        sb.AppendLine();
        sb.AppendLine("| Mismatch type | Expected | Found |");
        sb.AppendLine("|---|---:|---:|");
        foreach (var t in new[] { "MissingInErp", "MissingInExternal", "Duplicate", "AmountMismatch" })
            sb.AppendLine($"| {t} | {r.ExpectedByType.GetValueOrDefault(t)} | {r.FoundByType.GetValueOrDefault(t)} |");
        sb.AppendLine($"| **Total** | **{r.ExpectedMismatches}** | **{r.MismatchesFound}** |");
        sb.AppendLine();
        sb.AppendLine($"Matched {r.MismatchesMatched} of {r.ExpectedMismatches} expected; {r.Missed.Count} missed; {r.Unexpected.Count} unexpected. Reconciliation took {r.ReconciliationSeconds:0.0} s (run ids: {string.Join(", ", r.ReconciliationRunIds)}).");
        foreach (var m in r.Missed.Take(20)) sb.AppendLine($"- missed: {m.System} {m.Key} {m.Type}");
        foreach (var m in r.Unexpected.Take(20)) sb.AppendLine($"- unexpected: {m.System} {m.Key} {m.Type}");
        sb.AppendLine();
        sb.AppendLine("## Raw counters from the mock systems");
        sb.AppendLine();
        foreach (var (name, stats) in r.MockStats)
            sb.AppendLine($"- **{name}**: {string.Join(", ", stats.Select(kv => $"{kv.Key}={kv.Value:N0}"))}");
        return sb.ToString();
    }
}
