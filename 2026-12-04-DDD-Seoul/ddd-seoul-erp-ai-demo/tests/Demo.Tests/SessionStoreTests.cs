using System.Text.Json;
using Demo.WriteHost.Authorization;
using StackExchange.Redis;

namespace Demo.Tests;

public sealed class SessionStoreTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void In_memory_session_reserves_once_and_consumes_a_token_once()
    {
        var session = new InMemoryDemoSessionStore();

        Assert.True(session.TryReserve("demo.sales1@demo.local", "request-1"));
        Assert.False(session.TryReserve("demo.sales1@demo.local", "request-1"));

        var draft = SampleDraft();
        session.SaveDraft(draft);
        var loaded = session.FindDraft(draft.DraftId);
        Assert.NotNull(loaded);
        Assert.Equal("\"SO-2026-0042\"", loaded.Fields["orderNo"]);

        var token = session.IssueToken(SampleBinding());
        Assert.Equal(TokenConsumeStatus.Valid, session.TryConsumeToken(token).Status);
        Assert.Equal(TokenConsumeStatus.AlreadyConsumed, session.TryConsumeToken(token).Status);

        session.Clear();
        Assert.Null(session.FindDraft(draft.DraftId));
        Assert.Equal(TokenConsumeStatus.InvalidOrExpired, session.TryConsumeToken(token).Status);
        Assert.True(session.TryReserve("demo.sales1@demo.local", "request-1"));
    }

    [Fact]
    public void Garnet_session_roundtrip_when_the_pinned_server_is_up()
    {
        IConnectionMultiplexer mux;
        try
        {
            mux = ConnectionMultiplexer.Connect("127.0.0.1:6379,abortConnect=true,connectTimeout=1000,syncTimeout=2000");
            mux.GetDatabase().Ping();
        }
        catch (Exception ex) when (ex is RedisConnectionException or RedisTimeoutException or TimeoutException)
        {
            Assert.Skip("Pinned Garnet is not running on 127.0.0.1:6379.");
            return;
        }

        using (mux)
        {
            var session = new GarnetDemoSessionStore(mux, "ddd-seoul-demo-test:");
            session.Clear();
            Assert.True(session.TryReserve("demo.sales1@demo.local", "request-garnet"));
            Assert.False(session.TryReserve("demo.sales1@demo.local", "request-garnet"));

            var draft = SampleDraft();
            using (var held = session.TryAcquireDraftLock(draft.DraftId))
            {
                Assert.NotNull(held);
                session.SaveDraft(draft);
            }

            using var again = session.TryAcquireDraftLock(draft.DraftId);
            Assert.NotNull(again);

            var loaded = session.FindDraft(draft.DraftId);
            Assert.NotNull(loaded);
            Assert.Equal("\"SO-2026-0042\"", loaded.Fields["orderNo"]);
            Assert.Contains("orderNo", loaded.RequiredFields);

            var token = session.IssueToken(SampleBinding());
            var first = session.TryConsumeToken(token);
            var second = session.TryConsumeToken(token);
            Assert.Equal(TokenConsumeStatus.Valid, first.Status);
            Assert.Equal("demo.sales1@demo.local", first.Binding?.ActorEmail);
            Assert.Equal(TokenConsumeStatus.AlreadyConsumed, second.Status);

            session.Clear();
            Assert.Null(session.FindDraft(draft.DraftId));
            Assert.True(session.TryReserve("demo.sales1@demo.local", "request-garnet"));
            session.Clear();
        }
    }

    [Fact]
    public void Draft_json_keeps_fields_required_set_and_revision()
    {
        var draft = SampleDraft();
        draft.Revision = 2;
        var json = JsonSerializer.Serialize(draft, Json);
        var loaded = JsonSerializer.Deserialize<DraftState>(json, Json);

        Assert.NotNull(loaded);
        Assert.Equal(draft.DraftId, loaded.DraftId);
        Assert.Equal(2, loaded.Revision);
        Assert.Equal("\"SO-2026-0042\"", loaded.Fields["orderNo"]);
        Assert.Contains("orderNo", loaded.RequiredFields);
        Assert.Equal(new[] { "orderNo", "requestedDeliveryDate" }, loaded.FieldOrder);
    }

    private static DraftState SampleDraft() => new()
    {
        DraftId = "draft-1",
        ActorEmail = "demo.sales1@demo.local",
        ModuleName = "sales",
        OperationName = "change-delivery-date",
        RequestId = "request-1",
        FieldOrder = ["orderNo", "requestedDeliveryDate"],
        RequiredFields = new HashSet<string>(StringComparer.Ordinal) { "orderNo", "requestedDeliveryDate" },
        Fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["orderNo"] = "\"SO-2026-0042\""
        },
        ExpiresAtUtc = DateTimeOffset.Parse("2026-12-05T00:10:00Z")
    };

    private static PreviewTokenBinding SampleBinding() => new(
        "demo.sales1@demo.local",
        "sales",
        "change-delivery-date",
        PreviewConfirmationTokenStore.HashPayload("{\"orderNo\":\"SO-2026-0042\"}"),
        "request-1",
        "1.0.0");
}
