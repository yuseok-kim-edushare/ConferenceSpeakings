using System.Data.Common;
using Demo.Contracts;
using Demo.Erp;
using Demo.WriteHost.Hosting;
using StackExchange.Redis;

namespace Demo.WriteHost.Endpoints;

public static class DemoEndpoints
{
    public static WebApplication MapDemoEndpoints(this WebApplication app)
    {
        app.MapGet("/health", async (IDemoDbConnectionFactory database, IConnectionMultiplexer garnet, CancellationToken ct) =>
        {
            try
            {
                var latency = await garnet.GetDatabase().PingAsync();
                await using var connection = await database.OpenConnectionAsync(ct);
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT DB_NAME();";
                var name = (string?)await command.ExecuteScalarAsync(ct);
                return Results.Ok(new
                {
                    status = "ok",
                    database = name,
                    garnet = "ok",
                    garnetLatencyMs = latency.TotalMilliseconds
                });
            }
            catch (Exception ex) when (ex is DbException or InvalidOperationException or RedisConnectionException or RedisTimeoutException)
            {
                return Results.Json(
                    new { status = "degraded", message = ex.Message },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapPost("/api/demo/reset-state", (WriteControlService service) =>
        {
            service.ResetState();
            return Results.Ok(new { reset = true });
        });

        app.MapPost("/api/erp/orders/get", (SalesOrderGetRequest body, WriteControlService service, CancellationToken ct) =>
            Execute(() => service.GetOrderAsync(body.ActorEmail, body.OrderNo, ct)));

        app.MapPost("/api/audit", (AuditQueryRequest body, WriteControlService service, CancellationToken ct) =>
            Execute(() => service.GetAuditAsync(body.ActorEmail, body.Take, ct)));

        app.MapPost("/api/write/modules/list", (ModuleListRequest body, WriteControlService service, CancellationToken ct) =>
            Execute(() => service.ListAsync(body.ActorEmail, ct)));

        app.MapPost("/api/write/modules/schema", (ModuleSchemaRequest body, WriteControlService service, CancellationToken ct) =>
            Execute(() => service.GetSchemaAsync(body.ActorEmail, body.ModuleName, body.OperationName, ct)));

        app.MapPost("/api/write/draft/start", (ModuleDraftStartRequest body, WriteControlService service, CancellationToken ct) =>
            Execute(() => service.StartDraftAsync(body.ActorEmail, body.ModuleName, body.OperationName, body.RequestId, ct)));

        app.MapPost("/api/write/draft/set-field", (ModuleDraftSetFieldRequest body, WriteControlService service, CancellationToken ct) =>
            Execute(() => service.SetFieldAsync(body.ActorEmail, body.DraftId, body.FieldName, body.ValueText, ct)));

        app.MapPost("/api/write/draft/preview", (ModuleDraftPreviewRequest body, WriteControlService service, CancellationToken ct) =>
            Execute(() => service.PreviewAsync(body.ActorEmail, body.DraftId, ct)));

        app.MapPost("/api/write/draft/execute", (ModuleDraftExecuteRequest body, WriteControlService service, CancellationToken ct) =>
            Execute(() => service.ExecuteAsync(body.ActorEmail, body.DraftId, body.ConfirmationToken, ct)));

        return app;
    }

    private static async Task<IResult> Execute<T>(Func<Task<T>> action)
    {
        try
        {
            return Results.Ok(await action());
        }
        catch (WriteControlException ex)
        {
            return Results.Json(new ErrorResponse(ex.ErrorCode, ex.Message), statusCode: ex.StatusCode);
        }
        catch (DbException ex)
        {
            return Results.Json(
                new ErrorResponse("demo_database_unavailable", ex.Message),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
}
