using Demo.WriteHost.Authorization;

namespace Demo.Tests;

public sealed class ConfirmationTokenTests
{
    [Fact]
    public void Hash_is_stable_and_changes_with_the_payload()
    {
        var left = PreviewConfirmationTokenStore.HashPayload("{\"orderNo\":\"SO-2026-0042\"}");
        var right = PreviewConfirmationTokenStore.HashPayload("{\"orderNo\":\"SO-2026-0042\"}");
        var other = PreviewConfirmationTokenStore.HashPayload("{\"orderNo\":\"SO-2026-0044\"}");

        Assert.Equal(left, right);
        Assert.NotEqual(left, other);
        Assert.Equal(64, left.Length);
    }

    [Fact]
    public void Consume_is_one_time()
    {
        var store = new PreviewConfirmationTokenStore();
        var binding = SampleBinding();
        var token = store.Issue(binding);

        var first = store.TryConsume(token);
        var second = store.TryConsume(token);

        Assert.Equal(TokenConsumeStatus.Valid, first.Status);
        Assert.Equal(binding, first.Binding);
        Assert.Equal(TokenConsumeStatus.AlreadyConsumed, second.Status);
        Assert.Equal(binding, second.Binding);
    }

    [Fact]
    public void Unknown_token_is_not_reported_as_consumed()
    {
        var store = new PreviewConfirmationTokenStore();

        var result = store.TryConsume("missing-token");

        Assert.Equal(TokenConsumeStatus.InvalidOrExpired, result.Status);
    }

    [Fact]
    public void Expired_token_is_rejected_and_is_not_marked_consumed()
    {
        var clock = new DateTimeOffset(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);
        var store = new PreviewConfirmationTokenStore(() => clock);
        var token = store.Issue(SampleBinding());

        clock = clock.Add(PreviewConfirmationTokenStore.TokenLifetime);

        var expired = store.TryConsume(token);
        var replay = store.TryConsume(token);

        Assert.Equal(TokenConsumeStatus.InvalidOrExpired, expired.Status);
        Assert.Equal(TokenConsumeStatus.InvalidOrExpired, replay.Status);
    }

    [Fact]
    public void Clear_drops_active_and_consumed_tokens()
    {
        var store = new PreviewConfirmationTokenStore();
        var token = store.Issue(SampleBinding());
        Assert.Equal(TokenConsumeStatus.Valid, store.TryConsume(token).Status);

        store.Clear();

        Assert.Equal(TokenConsumeStatus.InvalidOrExpired, store.TryConsume(token).Status);
    }

    private static PreviewTokenBinding SampleBinding() => new(
        "demo.sales1@demo.local",
        "sales",
        "change-delivery-date",
        PreviewConfirmationTokenStore.HashPayload("{\"orderNo\":\"SO-2026-0042\"}"),
        "request-1",
        "1.0.0");
}
