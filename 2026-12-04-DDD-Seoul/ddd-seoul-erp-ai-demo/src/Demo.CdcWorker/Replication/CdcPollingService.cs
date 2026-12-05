namespace Demo.CdcWorker.Replication;

public sealed class CdcPollingOptions
{
    public CdcPollingOptions(TimeSpan interval)
    {
        if (interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval), "CDC poll interval must be positive.");

        Interval = interval;
    }

    public TimeSpan Interval { get; }
}

public sealed class CdcPollingService(
    CdcReplicationEngine engine,
    CdcPollingOptions options,
    ILogger<CdcPollingService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await SyncAsync(stoppingToken);
        using var timer = new PeriodicTimer(options.Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await SyncAsync(stoppingToken);
    }

    private async Task SyncAsync(CancellationToken ct)
    {
        try
        {
            await engine.SyncOnceAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "CDC sync failed.");
        }
    }
}
