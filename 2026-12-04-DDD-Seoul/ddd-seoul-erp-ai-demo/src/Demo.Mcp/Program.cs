using Demo.Mcp;
using Demo.Mcp.Read;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHttpContextAccessor();
builder.Services.AddHttpClient<WriteHostClient>(client =>
{
    var baseUrl = builder.Configuration["WriteHost:BaseUrl"] ?? "http://localhost:5100";
    client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(60);
});
builder.Services.AddHttpClient("cdc", client =>
{
    var baseUrl = builder.Configuration["CdcWorker:BaseUrl"] ?? "http://localhost:5300";
    client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(10);
});
builder.Services.AddSingleton(_ => new DemoDictionaryService(DemoDictionaryService.ResolveRoot(builder.Environment.ContentRootPath)));
builder.Services.AddSingleton(_ => new ReadDb(
    builder.Configuration["ReadDatabase:ConnectionString"]
    ?? throw new InvalidOperationException("ReadDatabase:ConnectionString is required.")));

builder.Services
    .AddMcpServer()
    .WithHttpTransport(options => options.Stateless = true)
    .WithToolsFromAssembly();

var app = builder.Build();
app.Services.GetRequiredService<DemoDictionaryService>();
app.Services.GetRequiredService<ReadDb>();

app.Use(async (context, next) =>
{
    if (context.Request.Headers.TryGetValue("X-Demo-Actor", out var actor)
        && !string.IsNullOrWhiteSpace(actor))
    {
        context.Items["DemoActor"] = actor.ToString().Trim();
    }

    await next();
});

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapMcp("/mcp");
app.Run();
