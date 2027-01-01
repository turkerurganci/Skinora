using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;
using static Skinora.Shared.Enums.MarketplaceOrderCloseReason;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T194 (9, doğrulama S1-2) — 05 §12.5: a plain read of the 30-second job can be a deadlock's
/// victim too. Each of them in turn: once, and until its retries have run out.
/// </summary>
public class DeadlineReadsTests : ClosingTestBase
{
    /// <summary>
    /// What one run has to do: an order of a suspended seller, one whose time is over, one half
    /// gone, and one whose clock still stands though the stop is over.
    /// </summary>
    private sealed record Work(
        MarketplaceOrder Restricted, MarketplaceOrder Late, MarketplaceOrder Half, MarketplaceOrder Stopped);

    private int _person;

    private async Task<Work> PrepareAsync()
    {
        async Task<MarketplaceOrder> OrderAsync(int minutes)
        {
            var number = Interlocked.Increment(ref _person);
            return await WaitAsync(
                (await SaveBuyerAsync(number)).Id, (await SaveSellerAsync(number)).Id,
                change: o => o.ApprovalDeadline = Current.AddMinutes(minutes));
        }
        var work = new Work(await OrderAsync(60), await OrderAsync(0), await OrderAsync(10), await OrderAsync(60));
        await ChangeAsync(db => db.Set<MarketplaceOrder>().Where(o => o.Id == work.Stopped.Id).ExecuteUpdateAsync(s => s
            .SetProperty(o => o.TimeoutFrozenAt, Current)
            .SetProperty(o => o.TimeoutFreezeReason, TimeoutFreezeReason.STEAM_OUTAGE)
            .SetProperty(o => o.TimeoutRemainingSeconds, 3600)));
        await ChangeAsync(db => db.Set<User>().Where(u => u.Id == work.Restricted.SellerId).ExecuteUpdateAsync(s => s
            .SetProperty(u => u.IsSuspended, true).SetProperty(u => u.SuspendedAt, Now)));
        return work;
    }

    private async Task<(bool Restricted, bool Late, bool Reminded, bool Runs)> DoneAsync(Work work) => (
        (await ReadOrderAsync(work.Restricted.Id)).CloseReason == ACCOUNT_RESTRICTED,
        (await ReadOrderAsync(work.Late.Id)).CloseReason == SELLER_NO_RESPONSE,
        (await EventsAsync<MarketplaceOrderApprovalReminderEvent>()).Count(e => e.OrderId == work.Half.Id) == 1,
        (await ReadOrderAsync(work.Stopped.Id)).TimeoutFrozenAt is null);

    /// <summary>With the stops read from the database, as the API host does.</summary>
    private ServiceProvider Job(params IInterceptor[] interceptors) => Closing(
        s => s.Replace(ServiceDescriptor.Scoped<IPlatformStops, StoredStops>()), interceptors);

    private sealed class StoredStops(AppDbContext db) : IPlatformStops
    {
        public async Task<PlatformStops> ReadAsync(CancellationToken cancellationToken) => new(
            await db.Set<SystemSetting>().AsNoTracking()
                .Where(s => s.Key == "platform.maintenance.active").Select(s => s.Value).SingleAsync(cancellationToken) == "true",
            false);
    }

    [Fact]
    public async Task Whichever_Read_Is_The_Victim_The_Run_Does_Everything()
    {
        var read = 1;
        for (var reached = true; reached; read++)
        {
            var work = await PrepareAsync();
            var victim = new PlainReadVictim(read, times: 1);
            await using var services = Job(victim);

            await RunDeadlinesAsync(services);

            Assert.True(await DoneAsync(work) == (true, true, true, true), $"read {read}: {victim.Text}");
            reached = victim.Text is not null;
        }
        Assert.InRange(read, 9, 100);
    }

    /// <summary>A read that cannot be made costs its own part of the run; the others are done, and the next run does the rest.</summary>
    [Fact]
    public async Task A_Read_That_Keeps_Failing_Costs_Only_Its_Own_Part()
    {
        var read = 1;
        for (var reached = true; reached; read++)
        {
            var work = await PrepareAsync();
            var victim = new PlainReadVictim(read, DeadlockRetry.MaxRetries + 1);
            await using (var services = Job(victim)) await RunDeadlinesAsync(services);

            var (restricted, late, reminded, runs) = await DoneAsync(work);
            Assert.True(new[] { restricted, late, reminded, runs }.Count(d => d) >= 3,
                $"read {read}: {(restricted, late, reminded, runs)}: {victim.Text}");

            await using (var services = Job()) await RunDeadlinesAsync(services);
            Assert.Equal((true, true, true, true), await DoneAsync(work));
            reached = victim.Text is not null;
        }
        Assert.InRange(read, 9, 100);
    }

    /// <summary>A closed marketplace is known to be closed though the first answer got lost.</summary>
    [Fact]
    public async Task The_Switch_Is_Read_Again()
    {
        var work = await PrepareAsync();
        await SetAsync("marketplace.enabled", "false");
        await using var services = Job(new PlainReadVictim(1, times: 1));

        await RunDeadlinesAsync(services);

        foreach (var order in new[] { work.Restricted, work.Late, work.Half, work.Stopped })
            Assert.Equal(MARKETPLACE_CLOSED, (await ReadOrderAsync(order.Id)).CloseReason);
    }

    /// <summary>It is not known whether the marketplace is open; the seller is not blamed for a closed one.</summary>
    [Fact]
    public async Task An_Unknown_Switch_Is_Asked_Again_Under_The_Lock()
    {
        var work = await PrepareAsync();
        await SetAsync("marketplace.enabled", "false");
        var victim = new PlainReadVictim(1, DeadlockRetry.MaxRetries + 1);
        await using var services = Job(victim);

        await RunDeadlinesAsync(services);

        Assert.Equal(MARKETPLACE_CLOSED, (await ReadOrderAsync(work.Late.Id)).CloseReason);
        Assert.Empty(await FaultsAsync());
        Assert.Empty(await EventsAsync<MarketplaceOrderApprovalReminderEvent>());
    }

    /// <summary>
    /// The <paramref name="number"/>th command outside a transaction fails as a deadlock's victim
    /// does, and the same command after it until it has failed <paramref name="times"/> times.
    /// </summary>
    private sealed class PlainReadVictim(int number, int times) : DbCommandInterceptor
    {
        private int _seen;
        private int _failed;

        /// <summary>The command that was chosen; null when there were not so many.</summary>
        public string? Text { get; private set; }

        private void Count(DbCommand command)
        {
            if (command.Transaction is not null) return;
            if (++_seen == number) Text = command.CommandText;
            if (Text is null || command.CommandText != Text || _failed >= times) return;
            _failed++;
            throw VictimAt.Error();
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Count(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Count(command);
            return ValueTask.FromResult(result);
        }
    }
}
