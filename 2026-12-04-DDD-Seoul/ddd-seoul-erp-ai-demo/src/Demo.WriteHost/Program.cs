using Demo.Contracts;
using Demo.Erp;
using Demo.Modules.Sales;
using Demo.WriteHost.Authorization;
using Demo.WriteHost.Endpoints;
using Demo.WriteHost.Hosting;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration["Database:ConnectionString"]
    ?? throw new InvalidOperationException("Database:ConnectionString is required.");
var commandTimeout = builder.Configuration.GetValue("Database:CommandTimeoutSeconds", 30);
if (commandTimeout <= 0)
    throw new InvalidOperationException("Database:CommandTimeoutSeconds must be positive.");

builder.Services.AddSingleton<IDemoDbConnectionFactory>(_ => new SqlServerDemoDbConnectionFactory(connectionString));
builder.Services.AddSingleton(sp =>
    new SalesOrderReadRepository(sp.GetRequiredService<IDemoDbConnectionFactory>(), commandTimeout));
builder.Services.AddSingleton<IAuditTrail>(sp =>
    new WriteAuditLogRepository(sp.GetRequiredService<IDemoDbConnectionFactory>(), commandTimeout));
var garnetConfiguration = builder.Configuration["Garnet:Configuration"]
    ?? throw new InvalidOperationException("Garnet:Configuration is required.");
var garnetInstance = builder.Configuration["Garnet:InstanceName"] ?? "ddd-seoul-demo:";
IConnectionMultiplexer garnet;
try
{
    garnet = ConnectionMultiplexer.Connect(garnetConfiguration);
    _ = garnet.GetDatabase().Ping();
}
catch (Exception ex)
{
    throw new InvalidOperationException(
        "Garnet is not accepting connections at " + garnetConfiguration + ". " +
        "Clone https://github.com/yuseok-kim-edushare/garnet.git branch yuseok-kim/graceful_shutdown-v2 " +
        "(https://github.com/microsoft/garnet/pull/1825) and run scripts/Start-Garnet.ps1. " +
        "Upstream Garnet and Redis are not substitutes.",
        ex);
}

builder.Services.AddSingleton(garnet);
builder.Services.AddSingleton<IDemoSessionStore>(_ => new GarnetDemoSessionStore(garnet, garnetInstance));
builder.Services.AddSingleton<RolePermissionStore>();
builder.Services.AddSingleton<IWriteModule, SalesWriteModule>();
builder.Services.AddSingleton(sp => new DemoModuleRegistry(sp.GetServices<IWriteModule>()));
builder.Services.AddSingleton(sp =>
    new DemoExecutionContextFactory(sp.GetRequiredService<IDemoDbConnectionFactory>(), commandTimeout));
builder.Services.AddSingleton<WriteControlService>();

var app = builder.Build();
app.MapDemoEndpoints();
app.Run();
