using System.Buffers;
using System.Globalization;
using System.Text;
using ErpBridge.Core.Domain;

namespace ErpBridge.Core.Reconciliation;

public static class ReconciliationCsv
{
    private static readonly SearchValues<char> QuoteTriggers = SearchValues.Create(",\"\n\r");

    public static readonly string[] Header =
        { "RunId", "BusinessDate", "System", "EntityType", "EntityKey", "MismatchType", "ErpValue", "ExternalValue", "Details" };

    public static string Write(ReconciliationRun run, IEnumerable<ReconciliationMismatch> mismatches)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', Header));
        foreach (var m in mismatches)
        {
            sb.AppendLine(string.Join(',', new[]
            {
                run.Id.ToString(CultureInfo.InvariantCulture),
                run.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                m.System.ToString(),
                m.EntityType,
                m.EntityKey,
                m.Type.ToString(),
                m.ErpValue ?? string.Empty,
                m.ExternalValue ?? string.Empty,
                m.Details
            }.Select(Escape)));
        }
        return sb.ToString();
    }

    /// <summary>RFC 4180 quoting, plus a guard against spreadsheet formula injection.</summary>
    public static string Escape(string value)
    {
        if (value.Length > 0 && IsFormulaStart(value)) value = "'" + value;
        var needsQuotes = value.AsSpan().IndexOfAny(QuoteTriggers) >= 0;
        return needsQuotes ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    private static bool IsFormulaStart(string value) =>
        value[0] is '=' or '+' or '@' or '\t' or '\r' ||
        (value[0] == '-' && (value.Length == 1 || !(char.IsDigit(value[1]) || value[1] == '.')));
}
