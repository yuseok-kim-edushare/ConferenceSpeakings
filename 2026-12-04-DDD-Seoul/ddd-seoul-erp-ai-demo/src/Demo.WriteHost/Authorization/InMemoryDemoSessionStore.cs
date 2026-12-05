using System.Collections.Concurrent;

namespace Demo.WriteHost.Authorization;

public sealed class InMemoryDemoSessionStore : IDemoSessionStore
{
    private readonly PreviewConfirmationTokenStore _tokens;
    private readonly RequestIdLedgerStore _ledger;
    private readonly object _gate = new();
    private readonly Dictionary<string, DraftState> _drafts = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public InMemoryDemoSessionStore()
        : this(new PreviewConfirmationTokenStore(), new RequestIdLedgerStore())
    {
    }

    public InMemoryDemoSessionStore(PreviewConfirmationTokenStore tokens, RequestIdLedgerStore ledger)
    {
        _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
        _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
    }

    public bool TryReserve(string actorEmail, string requestId) =>
        _ledger.TryReserve(actorEmail, requestId);

    public void SaveDraft(DraftState draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        lock (_gate)
        {
            _drafts[draft.DraftId] = draft;
        }
    }

    public DraftState? FindDraft(string draftId)
    {
        lock (_gate)
        {
            return _drafts.TryGetValue(draftId, out var draft) ? draft : null;
        }
    }

    public void RemoveDraft(string draftId)
    {
        lock (_gate)
        {
            _drafts.Remove(draftId);
        }
    }

    public string IssueToken(PreviewTokenBinding binding) => _tokens.Issue(binding);

    public TokenConsumeResult TryConsumeToken(string? token) => _tokens.TryConsume(token);

    public IDisposable? TryAcquireDraftLock(string draftId)
    {
        var gate = _locks.GetOrAdd(draftId, static _ => new SemaphoreSlim(1, 1));
        if (!gate.Wait(TimeSpan.FromSeconds(5)))
            return null;

        return new Releaser(gate);
    }

    public void Clear()
    {
        _tokens.Clear();
        _ledger.Clear();
        lock (_gate)
        {
            _drafts.Clear();
        }
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                gate.Release();
        }
    }
}
