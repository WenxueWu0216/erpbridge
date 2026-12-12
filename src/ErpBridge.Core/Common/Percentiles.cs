namespace ErpBridge.Core.Common;

public static class Percentiles
{
    /// <summary>Nearest-rank percentile. Returns null for an empty list.</summary>
    public static double? Of(IReadOnlyList<double> sortedValues, double percentile)
    {
        if (percentile is <= 0 or > 100) throw new ArgumentOutOfRangeException(nameof(percentile));
        if (sortedValues.Count == 0) return null;
        var rank = (int)Math.Ceiling(percentile / 100.0 * sortedValues.Count);
        return sortedValues[Math.Clamp(rank - 1, 0, sortedValues.Count - 1)];
    }

    public static (double? P50, double? P95, double? P99, double? Max) Summary(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        return (Of(sorted, 50), Of(sorted, 95), Of(sorted, 99), sorted.Count == 0 ? null : sorted[^1]);
    }
}
