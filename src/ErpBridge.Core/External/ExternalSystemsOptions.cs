namespace ErpBridge.Core.External;

public sealed class ExternalSystemsOptions
{
    public const string Section = "ExternalSystems";

    public string StoreBaseUrl { get; set; } = "http://localhost:5101";
    public string ShippingBaseUrl { get; set; } = "http://localhost:5102";
    public string AccountingBaseUrl { get; set; } = "http://localhost:5103";

    /// <summary>Per-request timeout. Kept short so a hung partner fails fast and goes through backoff.</summary>
    public int RequestTimeoutMs { get; set; } = 2000;
}
