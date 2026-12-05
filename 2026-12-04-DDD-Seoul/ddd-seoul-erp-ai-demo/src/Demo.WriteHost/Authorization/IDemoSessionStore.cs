namespace Demo.WriteHost.Authorization;

/// <summary>
/// Drafts, one-time confirmation tokens, and the request-id ledger.
/// The demo host uses Garnet. Tests use the in-memory implementation.
/// </summary>
public interface IDemoSessionStore
{
    bool TryReserve(string actorEmail, string requestId);

    void SaveDraft(DraftState draft);

    DraftState? FindDraft(string draftId);

    void RemoveDraft(string draftId);

    string IssueToken(PreviewTokenBinding binding);

    TokenConsumeResult TryConsumeToken(string? token);

    /// <summary>
    /// Serializes read-modify-write of one draft. Returns null when the lock is not acquired in time.
    /// </summary>
    IDisposable? TryAcquireDraftLock(string draftId);

    void Clear();
}
