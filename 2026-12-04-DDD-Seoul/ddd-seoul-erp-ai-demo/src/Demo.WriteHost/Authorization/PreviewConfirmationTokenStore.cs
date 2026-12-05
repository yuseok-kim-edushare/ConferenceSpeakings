using System.Security.Cryptography;
using System.Text;

namespace Demo.WriteHost.Authorization;

public sealed record PreviewTokenBinding(
    string ActorEmail,
    string ModuleName,
    string OperationName,
    string PayloadJsonHash,
    string RequestId,
    string ModuleVersion);

public enum TokenConsumeStatus
{
    Valid,
    AlreadyConsumed,
    InvalidOrExpired
}

public readonly record struct TokenConsumeResult(TokenConsumeStatus Status, PreviewTokenBinding? Binding);

/// <summary>
/// In-memory confirmation tokens for tests. The host uses <see cref="GarnetDemoSessionStore"/>.
/// Consume removes the token before the host compares actor, payload hash, or module version.
/// A second consume of the same token is <see cref="TokenConsumeStatus.AlreadyConsumed"/>, not a cache miss.
/// </summary>
public sealed class PreviewConfirmationTokenStore
{
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(10);

    private readonly Func<DateTimeOffset> _utcNow;
    private readonly object _gate = new();
    private readonly Dictionary<string, ActiveToken> _active = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PreviewTokenBinding> _consumed = new(StringComparer.Ordinal);

    public PreviewConfirmationTokenStore()
        : this(() => DateTimeOffset.UtcNow)
    {
    }

    public PreviewConfirmationTokenStore(Func<DateTimeOffset> utcNow)
    {
        _utcNow = utcNow ?? throw new ArgumentNullException(nameof(utcNow));
    }

    public string Issue(PreviewTokenBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        lock (_gate)
        {
            _active[token] = new ActiveToken(binding, _utcNow().Add(TokenLifetime));
        }

        return token;
    }

    public TokenConsumeResult TryConsume(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
            return new TokenConsumeResult(TokenConsumeStatus.InvalidOrExpired, null);

        var clean = token.Trim();
        lock (_gate)
        {
            if (_consumed.TryGetValue(clean, out var previous))
                return new TokenConsumeResult(TokenConsumeStatus.AlreadyConsumed, previous);

            if (!_active.Remove(clean, out var active))
                return new TokenConsumeResult(TokenConsumeStatus.InvalidOrExpired, null);

            if (active.ExpiresAtUtc <= _utcNow())
                return new TokenConsumeResult(TokenConsumeStatus.InvalidOrExpired, null);

            _consumed[clean] = active.Binding;
            return new TokenConsumeResult(TokenConsumeStatus.Valid, active.Binding);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _active.Clear();
            _consumed.Clear();
        }
    }

    public static string HashPayload(string payloadJson)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payloadJson ?? string.Empty));
        return Convert.ToHexStringLower(bytes);
    }

    private sealed record ActiveToken(PreviewTokenBinding Binding, DateTimeOffset ExpiresAtUtc);
}
