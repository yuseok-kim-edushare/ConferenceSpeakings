using System.Data.Common;
using Demo.Contracts;
using Demo.Erp;

namespace Demo.WriteHost.Hosting;

public sealed class DemoExecutionContext : IModuleExecutionContext
{
    private readonly IDemoDbConnectionFactory _connections;

    public DemoExecutionContext(string actor, IDemoDbConnectionFactory connections, int commandTimeoutSeconds)
    {
        if (string.IsNullOrWhiteSpace(actor))
            throw new ArgumentException("Actor email is required.", nameof(actor));
        if (commandTimeoutSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(commandTimeoutSeconds));

        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        Actor = actor.Trim();
        CommandTimeoutSeconds = commandTimeoutSeconds;
    }

    public string Actor { get; }
    public int CommandTimeoutSeconds { get; }

    public Task<DbConnection> OpenConnectionAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return _connections.OpenConnectionAsync(ct);
    }
}

public sealed class DemoExecutionContextFactory
{
    private readonly IDemoDbConnectionFactory _connections;
    private readonly int _commandTimeoutSeconds;

    public DemoExecutionContextFactory(IDemoDbConnectionFactory connections, int commandTimeoutSeconds)
    {
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        if (commandTimeoutSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(commandTimeoutSeconds));
        _commandTimeoutSeconds = commandTimeoutSeconds;
    }

    public IModuleExecutionContext Create(string actor)
        => new DemoExecutionContext(actor, _connections, _commandTimeoutSeconds);
}
