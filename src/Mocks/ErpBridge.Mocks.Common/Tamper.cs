namespace ErpBridge.Mocks.Common;

/// <summary>
/// Deliberate damage to a partner's records, so reconciliation has known differences to find.
/// The response lists exactly what was changed: that list is the ground truth the load test scores against.
/// </summary>
public sealed record TamperRequest(int DeleteCount, int DuplicateCount, int AmountMismatchCount = 0, DateOnly? Date = null);

public sealed record AmountChange(string Key, decimal OldAmount, decimal NewAmount);

public sealed record TamperResult(List<string> Deleted, List<string> Duplicated, List<AmountChange> AmountChanged);

public static class TamperPicker
{
    /// <summary>Picks distinct records for each kind of damage, with no overlap between kinds.</summary>
    public static (List<T> Delete, List<T> Duplicate, List<T> Amount) Pick<T>(List<T> candidates, TamperRequest request, FaultInjector random)
    {
        var shuffled = candidates.OrderBy(_ => random.Next(int.MaxValue)).ToList();
        var needed = request.DeleteCount + request.DuplicateCount + request.AmountMismatchCount;
        if (needed > shuffled.Count) throw new ArgumentException($"Asked to tamper with {needed} records but only {shuffled.Count} exist.");
        var delete = shuffled.Take(request.DeleteCount).ToList();
        var duplicate = shuffled.Skip(request.DeleteCount).Take(request.DuplicateCount).ToList();
        var amount = shuffled.Skip(request.DeleteCount + request.DuplicateCount).Take(request.AmountMismatchCount).ToList();
        return (delete, duplicate, amount);
    }
}
