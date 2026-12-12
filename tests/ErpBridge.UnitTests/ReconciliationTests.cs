using ErpBridge.Core.Domain;
using ErpBridge.Core.Reconciliation;

namespace ErpBridge.UnitTests;

public class ReconciliationEngineTests
{
    private static List<MismatchFinding> Compare(IEnumerable<ReconRecord> erp, IEnumerable<ReconRecord> ext) =>
        ReconciliationEngine.Compare(ExternalSystem.Accounting, "Invoice", erp, ext);

    [Fact]
    public void Identical_sets_have_no_mismatches()
    {
        var rows = new[] { new ReconRecord("INV-1", 10m), new ReconRecord("INV-2", 20m) };
        Assert.Empty(Compare(rows, rows));
    }

    [Fact]
    public void Record_only_in_erp_is_missing_in_external()
    {
        var finding = Assert.Single(Compare(new[] { new ReconRecord("INV-1", 10m, "status Pending") }, Array.Empty<ReconRecord>()));
        Assert.Equal(MismatchType.MissingInExternal, finding.Type);
        Assert.Equal("INV-1", finding.EntityKey);
        Assert.Equal("10.00", finding.ErpValue);
        Assert.Contains("status Pending", finding.Details, StringComparison.Ordinal);
    }

    [Fact]
    public void Record_only_in_external_is_missing_in_erp()
    {
        var finding = Assert.Single(Compare(Array.Empty<ReconRecord>(), new[] { new ReconRecord("INV-9", 99m) }));
        Assert.Equal(MismatchType.MissingInErp, finding.Type);
        Assert.Equal("99.00", finding.ExternalValue);
    }

    [Fact]
    public void Same_key_twice_on_the_external_side_is_a_duplicate()
    {
        var findings = Compare(new[] { new ReconRecord("INV-1", 10m) }, new[] { new ReconRecord("INV-1", 10m), new ReconRecord("INV-1", 10m) });
        var finding = Assert.Single(findings);
        Assert.Equal(MismatchType.Duplicate, finding.Type);
        Assert.Equal("2", finding.ExternalValue);
    }

    [Fact]
    public void Same_key_twice_in_the_erp_is_a_duplicate()
    {
        var findings = Compare(new[] { new ReconRecord("INV-1", 10m), new ReconRecord("INV-1", 10m) }, new[] { new ReconRecord("INV-1", 10m) });
        Assert.Equal(MismatchType.Duplicate, Assert.Single(findings).Type);
    }

    [Fact]
    public void Different_amounts_are_reported_with_both_values()
    {
        var finding = Assert.Single(Compare(new[] { new ReconRecord("INV-1", 10m) }, new[] { new ReconRecord("INV-1", 12.5m) }));
        Assert.Equal(MismatchType.AmountMismatch, finding.Type);
        Assert.Equal("10.00", finding.ErpValue);
        Assert.Equal("12.50", finding.ExternalValue);
    }

    [Fact]
    public void Sub_cent_differences_are_not_mismatches()
    {
        Assert.Empty(Compare(new[] { new ReconRecord("INV-1", 10m) }, new[] { new ReconRecord("INV-1", 10.004m) }));
    }

    [Fact]
    public void Records_without_amounts_are_only_checked_for_presence()
    {
        Assert.Empty(ReconciliationEngine.Compare(ExternalSystem.Shipping, "Shipment", new[] { new ReconRecord("SHP-1") }, new[] { new ReconRecord("SHP-1") }));
    }

    [Fact]
    public void Mixed_differences_are_all_found()
    {
        var erp = new[] { new ReconRecord("A", 1m), new ReconRecord("B", 2m), new ReconRecord("C", 3m) };
        var ext = new[] { new ReconRecord("B", 2.5m), new ReconRecord("C", 3m), new ReconRecord("C", 3m), new ReconRecord("D", 4m) };
        var types = Compare(erp, ext).Select(f => (f.EntityKey, f.Type)).OrderBy(x => x.EntityKey).ToList();
        Assert.Equal(new[]
        {
            ("A", MismatchType.MissingInExternal),
            ("B", MismatchType.AmountMismatch),
            ("C", MismatchType.Duplicate),
            ("D", MismatchType.MissingInErp)
        }, types);
    }
}

public class ReconciliationCsvTests
{
    private static readonly ReconciliationRun Run = new() { Id = 7, BusinessDate = new DateOnly(2026, 12, 1) };

    [Fact]
    public void Writes_header_and_one_row_per_mismatch()
    {
        var csv = ReconciliationCsv.Write(Run, new[]
        {
            new ReconciliationMismatch { System = ExternalSystem.Accounting, EntityType = "Invoice", EntityKey = "INV-1", Type = MismatchType.AmountMismatch, ErpValue = "10.00", ExternalValue = "12.00", Details = "x" }
        });
        var lines = csv.TrimEnd().Split(Environment.NewLine);
        Assert.Equal(2, lines.Length);
        Assert.Equal("RunId,BusinessDate,System,EntityType,EntityKey,MismatchType,ErpValue,ExternalValue,Details", lines[0]);
        Assert.Equal("7,2026-12-01,Accounting,Invoice,INV-1,AmountMismatch,10.00,12.00,x", lines[1]);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("=SUM(A1)", "'=SUM(A1)")]
    [InlineData("@cmd", "'@cmd")]
    [InlineData("-12.50", "-12.50")]
    [InlineData("-cmd", "'-cmd")]
    public void Escapes_values_safely(string input, string expected)
    {
        Assert.Equal(expected, ReconciliationCsv.Escape(input));
    }
}
