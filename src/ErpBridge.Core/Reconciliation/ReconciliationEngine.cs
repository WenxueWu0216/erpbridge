using System.Globalization;
using ErpBridge.Core.Domain;

namespace ErpBridge.Core.Reconciliation;

public sealed record ReconRecord(string Key, decimal? Amount = null, string? Note = null);

public sealed record MismatchFinding(
    ExternalSystem System, string EntityType, string EntityKey, MismatchType Type, string? ErpValue, string? ExternalValue, string Details);

/// <summary>
/// Pure comparison of two record sets keyed by a business key. No I/O, so every rule is unit-tested directly.
/// </summary>
public static class ReconciliationEngine
{
    public const decimal AmountTolerance = 0.005m;

    public static List<MismatchFinding> Compare(
        ExternalSystem system, string entityType, IEnumerable<ReconRecord> erp, IEnumerable<ReconRecord> external)
    {
        var findings = new List<MismatchFinding>();
        var erpGroups = erp.GroupBy(r => r.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var extGroups = external.GroupBy(r => r.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        foreach (var (key, rows) in erpGroups.Where(g => g.Value.Count > 1).OrderBy(g => g.Key, StringComparer.Ordinal))
            findings.Add(new MismatchFinding(system, entityType, key, MismatchType.Duplicate, rows.Count.ToString(CultureInfo.InvariantCulture), null,
                $"{entityType} {key} appears {rows.Count} times in the ERP."));

        foreach (var (key, rows) in extGroups.Where(g => g.Value.Count > 1).OrderBy(g => g.Key, StringComparer.Ordinal))
            findings.Add(new MismatchFinding(system, entityType, key, MismatchType.Duplicate, null, rows.Count.ToString(CultureInfo.InvariantCulture),
                $"{entityType} {key} appears {rows.Count} times in {system}."));

        foreach (var key in erpGroups.Keys.Except(extGroups.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal))
        {
            var row = erpGroups[key][0];
            findings.Add(new MismatchFinding(system, entityType, key, MismatchType.MissingInExternal, Describe(row), null,
                $"{entityType} {key} is in the ERP{(row.Note is null ? string.Empty : $" ({row.Note})")} but not in {system}."));
        }

        foreach (var key in extGroups.Keys.Except(erpGroups.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal))
        {
            var row = extGroups[key][0];
            findings.Add(new MismatchFinding(system, entityType, key, MismatchType.MissingInErp, null, Describe(row),
                $"{entityType} {key} is in {system} but not in the ERP."));
        }

        foreach (var key in erpGroups.Keys.Intersect(extGroups.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal))
        {
            var e = erpGroups[key][0];
            var x = extGroups[key][0];
            if (e.Amount is decimal ea && x.Amount is decimal xa && Math.Abs(ea - xa) > AmountTolerance)
            {
                findings.Add(new MismatchFinding(system, entityType, key, MismatchType.AmountMismatch,
                    ea.ToString("0.00", CultureInfo.InvariantCulture), xa.ToString("0.00", CultureInfo.InvariantCulture),
                    $"{entityType} {key}: ERP amount {ea:0.00} vs {system} amount {xa:0.00} (difference {xa - ea:0.00})."));
            }
        }

        return findings;
    }

    private static string? Describe(ReconRecord r) =>
        r.Amount is decimal a ? a.ToString("0.00", CultureInfo.InvariantCulture) : r.Note;
}
