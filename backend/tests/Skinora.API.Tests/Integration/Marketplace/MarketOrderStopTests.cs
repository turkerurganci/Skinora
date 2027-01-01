using System.Data.Common;
using System.Net;
using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Skinora.API.BackgroundJobs.Timeouts;
using Skinora.API.Monitoring;
using Skinora.API.Services;
using Skinora.API.Services.AdminSanctions;
using Skinora.Fraud.Application.Flags;
using Skinora.Fraud.Application.Sanctions;
using Skinora.Fraud.Domain.Entities;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Platform.Application.Audit;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Shared.Sanctions;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Account;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration.Marketplace;

/// <summary>
/// T194 (6, 7, 8, 10) — MK23 and MK24 over HTTP, and what reaches a waiting order through
/// the whole host: a listed address, a suspension, maintenance, a restart.
/// </summary>
public class MarketOrderStopTests : MarketReadTestBase
{
    private const string Listed = "0x3f5ce5fbfe3e9af3971dd833d26ba9b5c936f0be";
    private const string ReasonKey = "reason";

    private readonly SellingStandIns _steam = new();
    private User _seller = null!;
    private User _buyer = null!;
    private MarketplaceListing _listing = null!;
    private MarketplaceOrder _order = null!;

    protected override void Configure(IServiceCollection services) => _steam.Register(services);

    protected override async Task SeedAsync(AppDbContext context)
    {
        await base.SeedAsync(context);
        _seller = await MarketplaceSeed.SellerAsync(context);
        _buyer = await MarketplaceSeed.BuyerAsync(context);
        var product = MarketplaceSeed.Product();
        _listing = MarketplaceSeed.Listing(_seller, product);
        context.AddRange(product, _listing);
        await context.SaveChangesAsync();
        _order = MarketplaceSeed.Order(_listing, _buyer.Id);
        context.Add(_order);
        await context.SaveChangesAsync();
        (_listing.Status, _listing.ActiveOrderId) = (MarketplaceListingStatus.RESERVED, _order.Id);
        await context.SaveChangesAsync();
        _steam.Items[_seller.Id] = [SellingStandIns.Item(_listing.ItemAssetId)];
    }

    private Task<Answer> RejectAsync(Guid? userId, Guid? orderId = null) =>
        SendAsync(HttpMethod.Post, $"market/orders/{orderId ?? _order.Id}/reject", null, userId);

    private Task<Answer> WithdrawAsync(Guid? userId, Guid? orderId = null) =>
        SendAsync(HttpMethod.Post, $"market/orders/{orderId ?? _order.Id}/withdraw", null, userId);

    private async Task<MarketplaceOrder> ReadOrderAsync()
    {
        await using var db = CreateContext();
        return await db.Set<MarketplaceOrder>().AsNoTracking().SingleAsync(o => o.Id == _order.Id);
    }

    private async Task WithAsync<T>(Func<T, Task> run) where T : notnull
    {
        await using var scope = Services.CreateAsyncScope();
        await run(scope.ServiceProvider.GetRequiredService<T>());
    }

    // ---------------- over HTTP ----------------

    /// <summary>Criterion 10 — a session that was opened before the suspension.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_A_Signed_In_Unsuspended_User_Is_Served(bool reject)
    {
        var user = reject ? _seller : _buyer;
        Task<Answer> Ask(Guid? userId) => reject ? RejectAsync(userId) : WithdrawAsync(userId);
        Task SetUserAsync(bool suspended, bool deactivated) => ChangeAsync(db => db.Set<User>().Where(u => u.Id == user.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.IsSuspended, suspended).SetProperty(u => u.IsDeactivated, deactivated)));

        Assert.Equal(HttpStatusCode.Unauthorized, (await Ask(null)).Status);
        await SetUserAsync(suspended: true, deactivated: false);
        var suspended = await Ask(user.Id);
        Assert.Equal((HttpStatusCode.Forbidden, "ACCOUNT_SUSPENDED"), (suspended.Status, suspended.ErrorCode));
        await SetUserAsync(suspended: false, deactivated: true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Ask(user.Id)).Status);
        Assert.Equal(MarketplaceOrderStatus.AWAITING_SELLER, (await ReadOrderAsync()).Status);

        await SetUserAsync(suspended: false, deactivated: false);
        // 07 §13.1 — a closed marketplace ends what there is.
        await ChangeAsync(db => MarketplaceSeed.OpenAsync(db, open: false));
        var done = await Ask(user.Id);
        Assert.Equal(HttpStatusCode.OK, done.Status);
        Assert.All([suspended, done], a => Assert.Contains("no-store", a.Headers["Cache-Control"], StringComparison.Ordinal));
        Assert.Equal(
            reject ? MarketplaceOrderCloseReason.SELLER_REJECTED : MarketplaceOrderCloseReason.BUYER_WITHDREW,
            (await ReadOrderAsync()).CloseReason);
    }

    [Fact]
    public async Task Every_Refusal_Has_Its_Status_And_A_Repeat_Its_Answer()
    {
        async Task Refused(HttpStatusCode status, string code, Task<Answer> asked)
        {
            var answer = await asked;
            Assert.Equal((status, code), (answer.Status, answer.ErrorCode));
        }
        await Refused(HttpStatusCode.Forbidden, "NOT_ORDER_SELLER", RejectAsync(_buyer.Id));
        await Refused(HttpStatusCode.Forbidden, "NOT_ORDER_BUYER", WithdrawAsync(_seller.Id));
        await Refused(HttpStatusCode.NotFound, "ORDER_NOT_FOUND", RejectAsync(_seller.Id, Guid.NewGuid()));
        var stranger = Guid.Empty;
        await ChangeAsync(async db => stranger = (await MarketplaceSeed.SellerAsync(db, "Other")).Id);
        await Refused(HttpStatusCode.NotFound, "ORDER_NOT_FOUND", WithdrawAsync(stranger));

        var first = await WithdrawAsync(_buyer.Id);
        Assert.Equal(first.Data.GetRawText(), (await WithdrawAsync(_buyer.Id)).Data.GetRawText());
        await Refused(HttpStatusCode.Conflict, "ORDER_NOT_OPEN", RejectAsync(_seller.Id));
    }

    /// <summary>07 §13.3, §13.7: the body of MK21 in the reader's role, and nothing that leads to the other party.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_Answer_Is_The_Order_In_The_Readers_Role(bool reject)
    {
        var answer = await (reject ? RejectAsync(_seller.Id) : WithdrawAsync(_buyer.Id));

        Assert.Equal(["order"], Names(answer.Data));
        var order = answer.Data.GetProperty("order");
        Assert.Equal(
            [
                "orderId", "number", "role", "stage", "remainingSeconds", "isFrozen", "isExtended", "approvalTimeoutMinutes",
                "paymentTimeoutMinutes", "deliveryTimeoutMinutes", "item", "counterparty", "price", "commissionAmount",
                "networkFeeAmount", "totalAmount", "network", "sellerReceives", "listing", "closing", "nextOffer", "payoutState",
                "refundState", "paymentNotices", "remainingWithdrawals", "actions", "log", "createdAt",
            ],
            Names(order));
        Assert.Equal(["code", "detail", "note"], Names(order.GetProperty("closing")));
        Assert.Equal(
            reject ? ["reputationScore"] : ["sellerId", "displayName", "initial", "reputationScore"],
            Names(order.GetProperty("counterparty")));
        if (reject) Assert.Equal(["listingId", "status", "hiddenReasons"], Names(order.GetProperty("listing")));
        else Assert.Equal(JsonValueKind.Null, order.GetProperty("listing").ValueKind);
        Assert.Equal((reject ? "SELLER" : "BUYER", "CLOSED"),
            (order.GetProperty("role").GetString(), order.GetProperty("stage").GetString()));
        foreach (var secret in new[]
                 {
                     _seller.SteamId, _buyer.SteamId, $"{_seller.Id}", $"{_buyer.Id}", MarketplaceSeed.EthereumAddress,
                     MarketplaceSeed.BuyerRefundAddress, MarketplaceSeed.BuyerToken, "tradeoffer", _listing.ItemAssetId, "avatar",
                     "steamId", "assetId",
                 })
            Assert.DoesNotContain(secret, answer.All, StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> Names(JsonElement value) => value.EnumerateObject().Select(p => p.Name).ToList();

    // ---------------- the host's own wiring ----------------

    /// <summary>A consumer the mediator does not know is silent, and so is a port nobody answers.</summary>
    [Fact]
    public async Task The_Host_Listens_And_Answers_With_The_Real_Services()
    {
        await using var scope = Services.CreateAsyncScope();
        var services = scope.ServiceProvider;

        Assert.Contains(services.GetServices<INotificationHandler<AccountSuspendedEvent>>(), h => h is RestrictedAccountOrderConsumer);
        Assert.Contains(services.GetServices<INotificationHandler<FraudFlagCreatedEvent>>(), h => h is RestrictedAccountOrderConsumer);
        Assert.Contains(services.GetServices<INotificationHandler<MarketplaceOrderClosedEvent>>(), h => h is OrderClosingMeter);
        Assert.IsType<WaitingOrderTimeouts>(services.GetRequiredService<IWaitingOrderTimeouts>());
        Assert.IsType<PlatformStopsReader>(services.GetRequiredService<IPlatformStops>());
        Assert.IsType<PrometheusOrderClosingObserver>(services.GetRequiredService<IOrderClosingObserver>());
        Assert.NotNull(services.GetRequiredService<IMarketplaceOrderDeadlineJob>());
    }

    /// <summary>07 §13.1 answers and 05 §12.12: the label values are the closed lists, never a person.</summary>
    [Fact]
    public async Task A_Closing_Is_Counted_By_Reason_And_Network()
    {
        var counter = PrometheusOrderClosingObserver.Closings;
        Assert.Equal([ReasonKey, "network"], counter.LabelNames);
        var series = counter.WithLabels("BUYER_WITHDREW", "ETHEREUM");
        var before = series.Value;
        Assert.Equal(HttpStatusCode.OK, (await WithdrawAsync(_buyer.Id)).Status);

        await WithAsync<IPublisher>(async mediator =>
        {
            foreach (var closed in await EventsAsync<MarketplaceOrderClosedEvent>()) await mediator.Publish(closed);
        });

        Assert.Equal(before + 1, series.Value);
    }

    private async Task<List<T>> EventsAsync<T>()
    {
        await using var db = CreateContext();
        return (await db.Set<OutboxMessage>().AsNoTracking().ToListAsync())
            .Where(m => m.EventType.Contains(typeof(T).Name, StringComparison.Ordinal))
            .Select(m => JsonSerializer.Deserialize<T>(m.Payload)!).ToList();
    }

    // ---------------- a listed address ----------------

    private Task PinAsync(bool sellers) => ChangeAsync(db => db.Set<MarketplaceOrder>().ExecuteUpdateAsync(s => s
        .SetProperty(o => o.SellerPayoutAddress, sellers ? Listed : MarketplaceSeed.EthereumAddress.ToLowerInvariant())
        .SetProperty(o => o.BuyerRefundAddress, sellers ? MarketplaceSeed.BuyerRefundAddress : Listed)));

    /// <summary>
    /// Criterion 6, 02 §24.4 — the address is only in the order, in no profile. Its owner is
    /// flagged like any other owner of a listed address, and the order closes in the request.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Listing_An_Address_Flags_Its_Owner_And_Closes_The_Order(bool sellers)
    {
        await PinAsync(sellers);

        await WithAsync<IAdminSanctionsService>(async sanctions => Assert.Equal(
            AddSanctionedAddressStatus.Added,
            (await sanctions.AddAsync(
                _seller.Id, new AddSanctionedAddressRequest(Listed, "ETHEREUM", "MANUAL", "T194"), "10.0.0.7", default)).Status));

        var order = await ReadOrderAsync();
        Assert.Equal(
            (MarketplaceOrderStatus.CLOSED, MarketplaceOrderCloseReason.ACCOUNT_RESTRICTED,
                sellers ? MarketplaceRestrictedParty.SELLER : MarketplaceRestrictedParty.BUYER, null),
            (order.Status, order.CloseReason, order.RestrictedParty, order.BuyerTradeUrl));
        var flag = Assert.Single(await Context.Set<FraudFlag>().AsNoTracking().ToListAsync());
        Assert.Equal(((sellers ? _seller : _buyer).Id, FraudFlagType.SANCTIONS_MATCH), (flag.UserId, flag.Type));
        Assert.Single(await EventsAsync<MarketplaceOrderClosedEvent>());
    }

    /// <summary>
    /// Criterion 7, 05 §12.4 — an approval holds the seller's row while the address is listed.
    /// The match waits for it and then freezes the transaction it became. Without the lock it
    /// would have looked for transactions before there was one.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Match_Waits_For_The_Order_That_Is_Becoming_A_Transaction(bool sellers)
    {
        var owner = sellers ? _seller : _buyer;
        await using var approval = CreateContext();
        await using var approving = await approval.Database.BeginTransactionAsync();
        await using var scope = Services.CreateAsyncScope();
        // The read that makes sure of the row waits for the approval too, and would hide a
        // missing lock. So the approval begins right after it.
        var handler = new SanctionsViolationHandler(
            scope.ServiceProvider.GetRequiredService<IFraudFlagService>(),
            scope.ServiceProvider.GetRequiredService<AppDbContext>(),
            new AfterTheRowIsThere(
                scope.ServiceProvider.GetRequiredService<IMarketplaceAccountLifecycle>(),
                () => new MarketplaceAccounts(approval, null!).LockAsync([_seller.Id, _buyer.Id], default)));

        var match = Task.Run(() => handler.RecordRetroactiveMatchAsync(owner.Id, Listed, "MANUAL", default));
        Assert.NotSame(match, await Task.WhenAny(match, Task.Delay(TimeSpan.FromSeconds(3))));

        var sale = MarketplaceSeed.Sale(
            _seller.Id, TransactionStatus.SELLER_CONFIRMED, TransactionChannel.MARKETPLACE, buyerId: _buyer.Id);
        approval.Add(sale);
        await approval.SaveChangesAsync();
        await approving.CommitAsync();
        await match;

        var after = await Context.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == sale.Id);
        Assert.True(after.IsOnHold);
        Assert.Single(await Context.Set<FraudFlag>().AsNoTracking().ToListAsync());
    }

    private sealed class AfterTheRowIsThere(IMarketplaceAccountLifecycle real, Func<Task> then) : IMarketplaceAccountLifecycle
    {
        public async Task EnsureAsync(Guid userId, CancellationToken cancellationToken)
        {
            await real.EnsureAsync(userId, cancellationToken);
            await then();
        }

        public Task LockAsync(Guid userId, CancellationToken cancellationToken) => real.LockAsync(userId, cancellationToken);

        public Task EraseAsync(Guid userId, DateTime nowUtc, CancellationToken cancellationToken) =>
            real.EraseAsync(userId, nowUtc, cancellationToken);
    }

    /// <summary>Inside somebody's transaction the lock would come too late to be the first.</summary>
    [Fact]
    public async Task A_Match_Is_Not_Recorded_Inside_An_Open_Transaction()
    {
        await using var scope = Services.CreateAsyncScope();
        await using var open = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.BeginTransactionAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider
            .GetRequiredService<ISanctionsViolationHandler>().RecordRetroactiveMatchAsync(_seller.Id, Listed, "MANUAL", default));

        Assert.Contains("outside any open database transaction", error.Message, StringComparison.Ordinal);
        await open.CommitAsync();
        Assert.Equal(0, await Context.Set<FraudFlag>().CountAsync());
    }

    /// <summary>
    /// A match on the buyer and one on the seller, with "Buy" and the closing of an account,
    /// which take the same rows from the other side: everybody gets through, and no order of a
    /// flagged person is left when the job has been by.
    /// </summary>
    [Fact]
    public async Task Matches_Purchases_And_A_Closing_Account_Do_Not_Lock_Each_Other_Out()
    {
        Assert.Equal(HttpStatusCode.OK, (await WithdrawAsync(_buyer.Id)).Status);
        for (var round = 0; round < 5; round++)
        {
            User other = null!;
            await ChangeAsync(async db => other = await MarketplaceSeed.BuyerAsync(db, $"Leaving{round}"));
            var deletion = default(AccountDeleteOutcome);
            await Task.WhenAll(
                Task.Run(() => WithAsync<ISanctionsViolationHandler>(h => h.RecordRetroactiveMatchAsync(_buyer.Id, Listed, "MANUAL", default))),
                Task.Run(() => WithAsync<ISanctionsViolationHandler>(h => h.RecordRetroactiveMatchAsync(other.Id, Listed, "MANUAL", default))),
                PostAsync("market/orders", new
                {
                    clientRequestId = Guid.NewGuid(),
                    listingId = _listing.Id,
                    network = "ETHEREUM",
                    expectedPrice = "50.00",
                    expectedTotal = "51.00",
                }, _buyer.Id),
                Task.Run(() => WithAsync<IAccountLifecycleService>(async s => deletion = await s.DeleteAsync(other.Id, "SİL", default))));

            Assert.True(deletion is AccountDeleteOutcome.Success or AccountDeleteOutcome.HasActiveTransactions, $"{deletion}");
            await WithAsync<IOrderDeadlines>(d => d.RunAsync(default));
            Assert.Equal(0, await Context.Set<MarketplaceOrder>().CountAsync(o => o.Status == MarketplaceOrderStatus.AWAITING_SELLER));
            // The buyer may order again in the next round.
            await ChangeAsync(db => db.Set<FraudFlag>().Where(f => f.UserId == _buyer.Id).ExecuteDeleteAsync());
        }
        Assert.Equal(5, await Context.Set<FraudFlag>().CountAsync());
    }

    // ---------------- maintenance, an outage, a restart ----------------

    private async Task<Transaction> SaveSaleAsync(DateTime paymentDeadline)
    {
        var sale = MarketplaceSeed.Sale(_seller.Id, TransactionStatus.SELLER_CONFIRMED, TransactionChannel.P2P, buyerId: _buyer.Id);
        (sale.PaymentDeadline, sale.Network) = (paymentDeadline, BlockchainNetwork.TRON);
        await ChangeAsync(db =>
        {
            db.Add(sale);
            return Task.CompletedTask;
        });
        return sale;
    }

    /// <summary>Nothing probes Steam in a test; not known, it would hold the clocks after a maintenance.</summary>
    private void SteamIsThere() => Services.GetRequiredService<PlatformHealthMonitorState>()
        .Record(PlatformComponents.Steam, healthy: true, failureThreshold: 3, DateTime.UtcNow);

    /// <summary>One stop for both; what it returns is still the number of transactions (AD39 shows it).</summary>
    [Fact]
    public async Task A_Stop_Reaches_Transactions_And_Orders_But_Counts_Transactions()
    {
        SteamIsThere();
        await SaveSaleAsync(DateTime.UtcNow.AddMinutes(30));
        async Task<(bool Order, bool Sale)> FrozenAsync() => (
            (await ReadOrderAsync()).TimeoutFrozenAt is not null,
            await Context.Set<Transaction>().AsNoTracking().Select(t => t.TimeoutFrozenAt != null).SingleAsync());

        await WithAsync<ITimeoutFreezeService>(async freeze =>
        {
            // One network's trouble: the transaction stops, an order that waits for its seller does not (05 §12.6).
            const BlockchainNetwork Network = BlockchainNetwork.TRON;
            Assert.Equal(1, await freeze.FreezeManyAsync(TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION, Network, default));
            Assert.Equal((false, true), await FrozenAsync());
            Assert.Equal(1, await freeze.ResumeManyAsync(TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION, Network, default));

            Assert.Equal(1, await freeze.FreezeManyAsync(TimeoutFreezeReason.MAINTENANCE, default));
            Assert.Equal((true, true), await FrozenAsync());
            Assert.Equal(1, await freeze.ResumeManyAsync(TimeoutFreezeReason.MAINTENANCE, default));
            Assert.Equal((false, false), await FrozenAsync());
        });
    }

    /// <summary>
    /// The maintenance switch and a deadlock on the orders (doğrulama S4-4): tried again; and
    /// when it does not help the switch is thrown all the same and the job stops the orders.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(DeadlockRetry.MaxRetries + 1)]
    public async Task The_Maintenance_Switch_Outlives_A_Deadlock_On_The_Orders(int deadlocks)
    {
        SteamIsThere();
        await SaveSaleAsync(DateTime.UtcNow.AddMinutes(30));
        var isRetried = deadlocks <= DeadlockRetry.MaxRetries;
        foreach (var on in new[] { true, false })
        {
            var victim = new OrdersVictim(deadlocks);
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlServer(ConnectionString).AddInterceptors(victim).Options);
            await using var scope = Services.CreateAsyncScope();
            T With<T>(params object[] parts) => ActivatorUtilities.CreateInstance<T>(scope.ServiceProvider, [db, .. parts]);
            var clocks = With<WaitingOrderTimeouts>();
            var switcher = With<AdminMaintenanceService>(With<TimeoutFreezeService>(clocks), clocks);

            var outcome = on
                ? await switcher.FreezeAsync(
                    _seller.Id, new MaintenanceFreezeRequest("PLATFORM_MAINTENANCE", null, null), null, default)
                : await switcher.ResumeAsync(_seller.Id, null, default);

            Assert.Equal((true, 1, deadlocks), (outcome.State?.Active == on, outcome.State?.AffectedTransactions, victim.Failed));
            Assert.Equal(on, await Context.Set<Transaction>().AsNoTracking().Select(t => t.TimeoutFrozenAt != null).SingleAsync());
            Assert.Equal(isRetried ? on : !on, (await ReadOrderAsync()).TimeoutFrozenAt is not null);

            await WithAsync<IOrderDeadlines>(d => d.RunAsync(default));
            Assert.Equal(on, (await ReadOrderAsync()).TimeoutFrozenAt is not null);
        }
    }

    /// <summary>Fails what writes the orders' clocks, as SQL Server does with a deadlock's victim.</summary>
    private sealed class OrdersVictim(int times) : DbCommandInterceptor
    {
        public int Failed { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Failed >= times || !command.CommandText.Contains("[MarketplaceOrders]", StringComparison.Ordinal))
                return ValueTask.FromResult(result);
            Failed++;
            throw VictimAt.Error();
        }
    }

    /// <summary>Criterion 8 — the backend was off for ten minutes: the order gets them back, like a transaction.</summary>
    [Fact]
    public async Task A_Restart_After_An_Outage_Gives_The_Order_Its_Time_Back()
    {
        // The host recovers once by itself when it starts; the outage here is the one after that.
        _ = Services;
        var before = (await ReadOrderAsync()).ApprovalDeadline;
        await ChangeAsync(db => db.Set<SystemHeartbeat>().ExecuteUpdateAsync(s =>
            s.SetProperty(h => h.LastHeartbeat, DateTime.UtcNow.AddMinutes(-10))));

        await WithAsync<IRestartRecoveryService>(async recovery =>
            Assert.True((await recovery.RunAsync(default)).ExtensionApplied));

        Assert.InRange((await ReadOrderAsync()).ApprovalDeadline, before.AddMinutes(10), before.AddMinutes(12));
    }

    /// <summary>
    /// Doğrulama S4-2 — the recovery fails at the transactions, before, while or after it writes
    /// their times. The error goes on as before; the order is not closed for an end that is too
    /// early, gets its ten minutes once, and not again from a backend that starts a second time
    /// before the first one's heart beat.
    /// </summary>
    [Theory]
    [InlineData("FROM [Transactions]", false)]
    [InlineData("UPDATE [Transactions]", false)]
    [InlineData("UPDATE [SystemHeartbeats]", false)]
    [InlineData("FROM [Transactions]", true)]
    [InlineData("UPDATE [Transactions]", true)]
    [InlineData("UPDATE [SystemHeartbeats]", true)]
    public async Task A_Recovery_That_Fails_At_The_Transactions_Still_Gives_The_Order_Its_Time_Once(
        string failing, bool startsAgain)
    {
        _ = Services;
        await SaveSaleAsync(DateTime.UtcNow.AddMinutes(30));
        var end = DateTime.UtcNow.AddMinutes(-1);
        await ChangeAsync(async db =>
        {
            await db.Set<MarketplaceOrder>().ExecuteUpdateAsync(s => s.SetProperty(o => o.ApprovalDeadline, end));
            await db.Set<SystemHeartbeat>().ExecuteUpdateAsync(s =>
                s.SetProperty(h => h.LastHeartbeat, DateTime.UtcNow.AddMinutes(-10)));
        });

        var owed = new OwedOrderTime();
        var error = await Record.ExceptionAsync(() => RecoverAsync(owed, new FailingSql(failing)));
        Assert.IsType<InvalidDataException>(error?.GetBaseException());
        if (startsAgain)
        {
            owed = new OwedOrderTime();
            await RecoverAsync(owed);
        }
        for (var run = 0; run < 2; run++)
        {
            await using var scope = Services.CreateAsyncScope();
            await ActivatorUtilities.CreateInstance<OrderDeadlines>(
                scope.ServiceProvider, ActivatorUtilities.CreateInstance<WaitingOrderTimeouts>(scope.ServiceProvider, owed))
                .RunAsync(default);
        }

        var order = await ReadOrderAsync();
        Assert.Equal(MarketplaceOrderStatus.AWAITING_SELLER, order.Status);
        Assert.InRange(order.ApprovalDeadline, end.AddMinutes(10), end.AddMinutes(12));
    }

    /// <summary>The pass a backend makes when it starts, with the debts of that process.</summary>
    private async Task RecoverAsync(OwedOrderTime owed, params IInterceptor[] interceptors)
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(ConnectionString).AddInterceptors(interceptors).Options);
        await using var scope = Services.CreateAsyncScope();
        T With<T>(params object[] parts) => ActivatorUtilities.CreateInstance<T>(scope.ServiceProvider, [db, .. parts]);
        await With<RestartRecoveryService>(
            With<TimeoutSchedulingService>(), With<AuditLogger>(), With<WaitingOrderTimeouts>(owed)).RunAsync(default);
    }

    private sealed class FailingSql(string text) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default) =>
            command.CommandText.Contains(text, StringComparison.Ordinal)
                ? throw new InvalidDataException()
                : ValueTask.FromResult(result);
    }

    /// <summary>
    /// What the job is told: a maintenance an admin switched on, a Steam outage switched on or
    /// found by the probe, and "not known" before the first probe after a start.
    /// </summary>
    [Fact]
    public async Task The_Job_Knows_What_Stands_Still_Now()
    {
        async Task ExpectAsync(bool? maintenance, bool? steam) => await WithAsync<IPlatformStops>(async stops =>
            Assert.Equal(new PlatformStops(maintenance, steam), await stops.ReadAsync(default)));
        Task SwitchAsync(string? type) => ChangeAsync(async db =>
        {
            await MarketplaceSeed.SetAsync(db, "platform.maintenance.active", type is null ? "false" : "true");
            if (type is not null) await MarketplaceSeed.SetAsync(db, "platform.maintenance.type", type);
        });
        var probe = Services.GetRequiredService<PlatformHealthMonitorState>();
        var at = DateTime.UtcNow;

        await ExpectAsync(false, null);
        // Announced, not begun.
        await SwitchAsync("PLANNED_MAINTENANCE");
        await ExpectAsync(false, null);
        await SwitchAsync("PLATFORM_MAINTENANCE");
        await ExpectAsync(true, null);
        await SwitchAsync("STEAM_OUTAGE");
        await ExpectAsync(false, true);
        await SwitchAsync(null);

        probe.Record(PlatformComponents.Steam, healthy: true, failureThreshold: 2, at);
        await ExpectAsync(false, false);
        // One failed probe is not an outage yet, and no longer "fine".
        probe.Record(PlatformComponents.Steam, healthy: false, failureThreshold: 2, at);
        await ExpectAsync(false, null);
        probe.Record(PlatformComponents.Steam, healthy: false, failureThreshold: 2, at);
        await ExpectAsync(false, true);
        probe.Record(PlatformComponents.Steam, healthy: true, failureThreshold: 2, at);
        await ExpectAsync(false, false);
    }
}
