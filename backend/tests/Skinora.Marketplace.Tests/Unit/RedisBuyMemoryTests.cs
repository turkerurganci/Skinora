using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Infrastructure.Orders;
using Skinora.Marketplace.Tests.Common;
using StackExchange.Redis;

namespace Skinora.Marketplace.Tests.Unit;

/// <summary>T193 — failed attempts and running requests over a real Redis protocol (02 §24.6, 06 §9.7).</summary>
[Trait("Category", "Unit")]
public class RedisBuyMemoryTests(RedisServer redis) : IClassFixture<RedisServer>
{
    private const int Limit = 10;
    private static readonly DateTime Now = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(Now));
    private readonly Guid _buyer = Guid.NewGuid();

    private RedisBuyMemory Memory(IConnectionMultiplexer? connection = null) =>
        new(connection ?? redis.Connection, _clock, NullLogger<RedisBuyMemory>.Instance) { Patience = RedisServer.Patience };

    /// <summary>As the server has it.</summary>
    private RedisBuyMemory ImpatientMemory(IConnectionMultiplexer connection) =>
        new(connection, _clock, NullLogger<RedisBuyMemory>.Instance);

    private IDatabase Db => redis.Connection.GetDatabase();
    private string AttemptsKey => $"skinora:market:failed-buy:{_buyer}";

    private async Task FailAsync(int times)
    {
        for (var i = 0; i < times; i++) await Memory().RecordFailedAttemptAsync(_buyer, Limit);
    }

    // ---------------- failed attempts ----------------

    [Fact]
    public async Task The_Tenth_Within_An_Hour_Starts_An_Hour_Of_Waiting()
    {
        await FailAsync(9);
        Assert.Equal(0, await Memory().BlockedForSecondsAsync(_buyer, Limit));
        _clock.Advance(TimeSpan.FromMinutes(50));
        await FailAsync(1);

        Assert.Equal(3600, await Memory().BlockedForSecondsAsync(_buyer, Limit));
        // The nine are older than an hour long before the hour is over.
        _clock.Advance(TimeSpan.FromMinutes(60) - TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, await Memory().BlockedForSecondsAsync(_buyer, Limit));
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(0, await Memory().BlockedForSecondsAsync(_buyer, Limit));
        Assert.Equal(0, await Memory().BlockedForSecondsAsync(Guid.NewGuid(), Limit));
    }

    [Fact]
    public async Task An_Attempt_Older_Than_An_Hour_Is_Not_Counted()
    {
        await FailAsync(9);
        _clock.Advance(TimeSpan.FromHours(1));
        await FailAsync(9);
        Assert.Equal(0, await Memory().BlockedForSecondsAsync(_buyer, Limit));

        await FailAsync(1);
        Assert.Equal(3600, await Memory().BlockedForSecondsAsync(_buyer, Limit));
    }

    /// <summary>After the hour one more attempt must not block again at once.</summary>
    [Fact]
    public async Task After_The_Hour_The_Count_Starts_From_Nothing()
    {
        await FailAsync(10);
        _clock.Advance(TimeSpan.FromHours(1));

        await FailAsync(9);
        Assert.Equal(0, await Memory().BlockedForSecondsAsync(_buyer, Limit));
        await FailAsync(1);
        Assert.Equal(3600, await Memory().BlockedForSecondsAsync(_buyer, Limit));
    }

    /// <summary>Some ran beside the tenth and end after it.</summary>
    [Fact]
    public async Task What_Ends_During_The_Hour_Does_Not_Make_It_Longer()
    {
        await FailAsync(10);
        _clock.Advance(TimeSpan.FromMinutes(20));
        await FailAsync(3);

        Assert.Equal(2400, await Memory().BlockedForSecondsAsync(_buyer, Limit));
    }

    [Fact]
    public async Task Attempts_At_The_Same_Moment_All_Count()
    {
        await Task.WhenAll(Enumerable.Range(0, 9).Select(_ => Task.Run(() => Memory().RecordFailedAttemptAsync(_buyer, Limit))));
        Assert.Equal(9, await Db.SortedSetLengthAsync(AttemptsKey));
        Assert.Equal(0, await Memory().BlockedForSecondsAsync(_buyer, Limit));
        Assert.InRange((await Db.KeyTimeToLiveAsync(AttemptsKey))!.Value, TimeSpan.FromMinutes(59), TimeSpan.FromMinutes(60));
    }

    [Fact]
    public async Task A_Key_Of_Another_Type_Means_Nothing_And_Is_Written_Over()
    {
        await Db.StringSetAsync(AttemptsKey, "junk");
        Assert.Equal(0, await Memory().BlockedForSecondsAsync(_buyer, Limit));

        await Db.StringSetAsync(AttemptsKey, "junk");
        await FailAsync(10);
        Assert.Equal(3600, await Memory().BlockedForSecondsAsync(_buyer, Limit));
    }

    // ---------------- running requests ----------------

    [Fact]
    public async Task One_Request_Runs_Once_At_A_Time()
    {
        var id = Guid.NewGuid();
        var first = RunningRequest.Of(_buyer, id);
        Assert.True(await Memory().TryStartAsync(first));

        var second = RunningRequest.Of(_buyer, id);
        Assert.False(await Memory().TryStartAsync(second));
        // The refused one ends without taking the first one's mark along.
        await Memory().FinishAsync(second);
        Assert.False(await Memory().TryStartAsync(second));
        // The same id of somebody else, and another id of the same buyer.
        Assert.True(await Memory().TryStartAsync(RunningRequest.Of(Guid.NewGuid(), id)));
        Assert.True(await Memory().TryStartAsync(RunningRequest.Of(_buyer, Guid.NewGuid())));

        await Memory().FinishAsync(first);
        Assert.True(await Memory().TryStartAsync(second));
    }

    /// <summary>The process died in the middle: the mark must not lock the request out for ever.</summary>
    [Fact]
    public async Task A_Mark_Goes_Away_By_Itself()
    {
        var request = RunningRequest.Of(_buyer, Guid.NewGuid());
        await Memory().TryStartAsync(request);

        var left = await Db.KeyTimeToLiveAsync($"skinora:market:order-request:{_buyer}:{request.ClientRequestId}");
        Assert.InRange(left!.Value, TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(60));
    }

    // ---------------- Redis off or slow ----------------

    [Fact]
    public async Task With_Redis_Off_Nobody_Is_Blocked_And_Every_Request_Runs()
    {
        await using var nothing = RedisServer.ConnectToNothing();
        await AssertNothingKnownAsync(ImpatientMemory(nothing));
    }

    [Fact]
    public async Task With_A_Redis_That_Does_Not_Answer_No_Call_Waits_Long()
    {
        await FailAsync(10);
        using var proxy = new StallingProxy(redis.Port);
        await using var connection = await ConnectionMultiplexer.ConnectAsync($"127.0.0.1:{proxy.Port}");
        Assert.Equal(3600, await Memory(connection).BlockedForSecondsAsync(_buyer, Limit));
        proxy.Stall();

        Assert.Equal(TimeSpan.FromMilliseconds(250), ImpatientMemory(connection).Patience);
        await AssertNothingKnownAsync(ImpatientMemory(connection));
    }

    private async Task AssertNothingKnownAsync(RedisBuyMemory memory)
    {
        var time = Stopwatch.StartNew();
        Assert.Equal(0, await memory.BlockedForSecondsAsync(_buyer, Limit));
        await memory.RecordFailedAttemptAsync(_buyer, Limit);
        var request = RunningRequest.Of(_buyer, Guid.NewGuid());
        Assert.True(await memory.TryStartAsync(request));
        Assert.True(await memory.TryStartAsync(request));
        await memory.FinishAsync(request);
        // Five calls, 250 ms each at most; the client's own patience would be 5 seconds each.
        Assert.InRange(time.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(4));
    }
}
