namespace Demo.WriteHost.Authorization;

/// <summary>
/// In-memory request-id ledger for tests. The host keeps the same ledger in Garnet for 30 days.
/// </summary>
public sealed class RequestIdLedgerStore
{
    private readonly object _gate = new();
    private readonly HashSet<string> _reserved = new(StringComparer.Ordinal);

    public bool TryReserve(string actorEmail, string requestId)
    {
        var key = $"{actorEmail.Trim().ToLowerInvariant()}\0{requestId.Trim()}";
        lock (_gate)
        {
            return _reserved.Add(key);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _reserved.Clear();
        }
    }
}
