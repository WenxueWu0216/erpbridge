namespace ErpBridge.Mocks.Store;

public sealed class StoreMockOptions
{
    public int SeedOrdersOnStartup { get; set; }
    /// <summary>0 disables the trickle of new orders.</summary>
    public int AutoGenerateEveryMs { get; set; }
    public int AutoGenerateBatch { get; set; } = 1;
}

/// <summary>Keeps a slow trickle of new orders coming so the portal has live data in the demo.</summary>
public sealed class AutoOrderGenerator : BackgroundService
{
    private readonly StoreOrderBook _book;
    private readonly StoreMockOptions _options;

    public AutoOrderGenerator(StoreOrderBook book, Microsoft.Extensions.Options.IOptions<StoreMockOptions> options)
    {
        _book = book;
        _options = options.Value;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.SeedOrdersOnStartup > 0) _book.Generate(_options.SeedOrdersOnStartup);
        if (_options.AutoGenerateEveryMs <= 0) return;

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_options.AutoGenerateEveryMs));
        while (await timer.WaitForNextTickAsync(stoppingToken))
            _book.Generate(Math.Max(1, _options.AutoGenerateBatch));
    }
}
