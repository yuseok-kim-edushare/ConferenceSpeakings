using System.Data.Common;
using Demo.Erp;
using Demo.Modules.Sales;
using Demo.WriteHost.Authorization;
using Demo.WriteHost.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Demo.Tests;

internal static class TestHost
{
    public const string ConnectionString =
        "Server=localhost;Database=DemoERP;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=15";

    public const string ReadConnectionString =
        "Server=localhost;Database=DemoERP_Read;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=15";

    public static WriteControlService Create(
        IDemoDbConnectionFactory database,
        IAuditTrail audit,
        RolePermissionStore? permissions = null)
    {
        permissions ??= new RolePermissionStore();
        return new WriteControlService(
            new DemoModuleRegistry([new SalesWriteModule()]),
            permissions,
            new InMemoryDemoSessionStore(),
            new DemoExecutionContextFactory(database, 30),
            new SalesOrderReadRepository(database, 30),
            audit,
            NullLogger<WriteControlService>.Instance);
    }
}

internal sealed class ThrowingDatabase : IDemoDbConnectionFactory
{
    public Task<DbConnection> OpenConnectionAsync(CancellationToken ct)
        => throw new InvalidOperationException("This test must not open SQL.");
}

internal sealed class RecordingAudit : IAuditTrail
{
    public List<AuditEntry> Entries { get; } = [];

    public Task AppendAsync(AuditEntry entry, CancellationToken ct)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AuditRecord>> ListRecentAsync(int take, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<AuditRecord>>([]);
}
