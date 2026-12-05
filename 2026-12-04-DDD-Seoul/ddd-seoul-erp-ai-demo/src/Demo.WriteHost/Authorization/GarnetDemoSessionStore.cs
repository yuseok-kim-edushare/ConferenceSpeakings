using System.Security.Cryptography;
using System.Text.Json;
using StackExchange.Redis;

namespace Demo.WriteHost.Authorization;

/// <summary>
/// Redis-protocol session store for the Garnet PR 1825 branch.
/// Consume is GETDEL, then a short-lived tombstone so a second use is
/// <see cref="TokenConsumeStatus.AlreadyConsumed"/> rather than a cache miss.
/// Draft updates take a SET NX lock. Release deletes the lock only when the token still matches.
/// </summary>
public sealed class GarnetDemoSessionStore : IDemoSessionStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan LockTtl = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LockWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ConsumedTombstoneTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan LedgerTtl = TimeSpan.FromDays(30);

    private readonly IConnectionMultiplexer _garnet;
    private readonly string _prefix;

    public GarnetDemoSessionStore(IConnectionMultiplexer garnet, string? instanceName)
    {
        _garnet = garnet ?? throw new ArgumentNullException(nameof(garnet));
        _prefix = string.IsNullOrWhiteSpace(instanceName) ? "ddd-seoul-demo:" : instanceName;
    }

    public bool TryReserve(string actorEmail, string requestId)
    {
        var key = (RedisKey)$"{_prefix}ledger:{actorEmail.Trim().ToLowerInvariant()}\0{requestId.Trim()}";
        return Database.StringSet(key, "1", LedgerTtl, When.NotExists);
    }

    public void SaveDraft(DraftState draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var ttl = draft.ExpiresAtUtc - DateTimeOffset.UtcNow;
        if (ttl < TimeSpan.FromSeconds(1))
            ttl = TimeSpan.FromSeconds(1);

        Database.StringSet(DraftKey(draft.DraftId), JsonSerializer.Serialize(draft, JsonOptions), ttl);
    }

    public DraftState? FindDraft(string draftId)
    {
        var value = Database.StringGet(DraftKey(draftId));
        if (value.IsNullOrEmpty)
            return null;

        return JsonSerializer.Deserialize<DraftState>((string)value!, JsonOptions);
    }

    public void RemoveDraft(string draftId) => Database.KeyDelete(DraftKey(draftId));

    public string IssueToken(PreviewTokenBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        Database.StringSet(
            TokenKey(token),
            JsonSerializer.Serialize(binding, JsonOptions),
            PreviewConfirmationTokenStore.TokenLifetime);
        return token;
    }

    public TokenConsumeResult TryConsumeToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
            return new TokenConsumeResult(TokenConsumeStatus.InvalidOrExpired, null);

        var clean = token.Trim();
        var active = Database.StringGetDelete(TokenKey(clean));
        if (!active.IsNullOrEmpty)
        {
            Database.StringSet(ConsumedKey(clean), active, ConsumedTombstoneTtl);
            var binding = JsonSerializer.Deserialize<PreviewTokenBinding>((string)active!, JsonOptions);
            return new TokenConsumeResult(TokenConsumeStatus.Valid, binding);
        }

        var consumed = Database.StringGet(ConsumedKey(clean));
        if (consumed.IsNullOrEmpty)
            return new TokenConsumeResult(TokenConsumeStatus.InvalidOrExpired, null);

        var previous = JsonSerializer.Deserialize<PreviewTokenBinding>((string)consumed!, JsonOptions);
        return new TokenConsumeResult(TokenConsumeStatus.AlreadyConsumed, previous);
    }

    public IDisposable? TryAcquireDraftLock(string draftId)
    {
        var key = LockKey(draftId);
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var database = Database;
        var deadline = DateTime.UtcNow + LockWait;
        while (true)
        {
            if (database.StringSet(key, token, LockTtl, When.NotExists))
                return new LockLease(database, key, token);

            if (DateTime.UtcNow >= deadline)
                return null;

            Thread.Sleep(40);
        }
    }

    public void Clear()
    {
        var database = Database;
        foreach (var endpoint in _garnet.GetEndPoints())
        {
            var server = _garnet.GetServer(endpoint);
            if (!server.IsConnected || server.IsReplica)
                continue;

            foreach (var key in server.Keys(pattern: _prefix + "*"))
                database.KeyDelete(key);
        }
    }

    private IDatabase Database => _garnet.GetDatabase();

    private RedisKey DraftKey(string draftId) => $"{_prefix}draft:{draftId}";

    private RedisKey TokenKey(string token) => $"{_prefix}token:{token}";

    private RedisKey ConsumedKey(string token) => $"{_prefix}token-used:{token}";

    private RedisKey LockKey(string draftId) => $"{_prefix}lock:{draftId}";

    private sealed class LockLease(IDatabase database, RedisKey key, string token) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 1)
                return;

            // Garnet does not implement Redis 8.4 conditional DEL. Compare-and-delete
            // stays a condition transaction so a lock whose token changed is left alone.
#pragma warning disable SER301
            var transaction = database.CreateTransaction();
            transaction.AddCondition(Condition.StringEqual(key, token));
            _ = transaction.KeyDeleteAsync(key);
            transaction.Execute();
#pragma warning restore SER301
        }
    }
}
