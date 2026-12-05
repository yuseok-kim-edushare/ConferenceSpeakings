using System.Text.Json.Serialization;
using Demo.CdcWorker.Replication;
using Demo.CdcWorker.Transforms;

var builder = WebApplication.CreateBuilder(args);

var source = builder.Configuration["Databases:Source"]
    ?? throw new InvalidOperationException("Databases:Source is required.");
var read = builder.Configuration["Databases:Read"]
    ?? throw new InvalidOperationException("Databases:Read is required.");
var hmacKey = builder.Configuration["Cdc:HmacKey"];
if (string.IsNullOrWhiteSpace(hmacKey))
    hmacKey = ColumnTransformPolicy.DefaultHmacKey;

var intervalSeconds = builder.Configuration.GetValue("Cdc:PollIntervalSeconds", 1);
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
});

builder.Services.AddSingleton(new ColumnTransformPolicy(hmacKey));
builder.Services.AddSingleton(sp => new CdcReplicationEngine(
    source,
    read,
    sp.GetRequiredService<ColumnTransformPolicy>(),
    sp.GetRequiredService<ILogger<CdcReplicationEngine>>()));
builder.Services.AddSingleton(new CdcPollingOptions(TimeSpan.FromSeconds(intervalSeconds)));
builder.Services.AddHostedService<CdcPollingService>();

var app = builder.Build();

app.MapGet("/health", async (CdcReplicationEngine engine, CancellationToken ct) =>
{
    var healthy = await engine.CheckHealthAsync(ct);
    return healthy
        ? Results.Ok(new { status = "ok" })
        : Results.Json(new { status = "degraded" }, statusCode: StatusCodes.Status503ServiceUnavailable);
});

app.MapGet("/api/cdc/status", async (CdcReplicationEngine engine, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await engine.GetStatusAsync(ct));
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        return Results.Json(new { status = "error", message = ex.Message }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

app.MapPost("/api/cdc/sync-now", async (CdcReplicationEngine engine, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await engine.SyncOnceAsync(ct));
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        return Results.Json(new { status = "error", message = ex.Message }, statusCode: StatusCodes.Status500InternalServerError);
    }
});

app.Run();
