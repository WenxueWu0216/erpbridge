using System.Globalization;
using ErpBridge.Infrastructure;

namespace ErpBridge.LoadTest;

public sealed class LoadTestOptions
{
    public int Orders { get; set; } = 10_000;
    public int RatePerSecond { get; set; } = 50;
    public double TimeoutRate { get; set; } = 0.03;
    public double ErrorRate { get; set; } = 0.04;
    public double BadPayloadRate { get; set; } = 0.02;
    public double DuplicateRate { get; set; } = 0.01;
    public int TimeoutDelayMs { get; set; } = 3000;
    /// <summary>Accounting goes fully down for this long, part-way through the run, to force dead letters.</summary>
    public int OutageSeconds { get; set; } = 45;
    public double OutageAtFraction { get; set; } = 0.4;
    public int TamperDeletes { get; set; } = 10;
    public int TamperDuplicates { get; set; } = 5;
    public int TamperAmounts { get; set; } = 15;
    public string ApiUrl { get; set; } = "http://localhost:5080";
    public string StoreUrl { get; set; } = "http://localhost:5101";
    public string ShippingUrl { get; set; } = "http://localhost:5102";
    public string AccountingUrl { get; set; } = "http://localhost:5103";
    public DatabaseProvider Provider { get; set; } = DatabaseProvider.SqlServer;
    public string ConnectionString { get; set; } =
        "Server=localhost,14333;Database=ErpBridge;User Id=sa;Password=ErpBridge#Local2026;TrustServerCertificate=True;Encrypt=False";
    public string OperatorUser { get; set; } = "operator";
    public string OperatorPassword { get; set; } = "Operator#2026";
    public string OutputDirectory { get; set; } = "docs/results";
    public int DrainTimeoutMinutes { get; set; } = 30;
    public string Environment { get; set; } = "";

    public static LoadTestOptions Parse(string[] args)
    {
        var o = new LoadTestOptions();
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Missing value for {args[i]}");
            int NextInt() => int.Parse(Next(), CultureInfo.InvariantCulture);
            double NextDouble() => double.Parse(Next(), CultureInfo.InvariantCulture);
            switch (args[i])
            {
                case "--orders": o.Orders = NextInt(); break;
                case "--rate": o.RatePerSecond = NextInt(); break;
                case "--timeout-rate": o.TimeoutRate = NextDouble(); break;
                case "--error-rate": o.ErrorRate = NextDouble(); break;
                case "--bad-payload-rate": o.BadPayloadRate = NextDouble(); break;
                case "--duplicate-rate": o.DuplicateRate = NextDouble(); break;
                case "--outage-seconds": o.OutageSeconds = NextInt(); break;
                case "--outage-at": o.OutageAtFraction = NextDouble(); break;
                case "--api": o.ApiUrl = Next(); break;
                case "--store": o.StoreUrl = Next(); break;
                case "--shipping": o.ShippingUrl = Next(); break;
                case "--accounting": o.AccountingUrl = Next(); break;
                case "--db-provider": o.Provider = Enum.Parse<DatabaseProvider>(Next(), true); break;
                case "--db": o.ConnectionString = Next(); break;
                case "--out": o.OutputDirectory = Next(); break;
                case "--drain-timeout-minutes": o.DrainTimeoutMinutes = NextInt(); break;
                case "--environment": o.Environment = Next(); break;
                default: throw new ArgumentException($"Unknown option {args[i]}");
            }
        }
        return o;
    }
}
