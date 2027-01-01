using System.Collections.Concurrent;
using System.Data.Common;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
using MediatR;
using Medallion.Threading;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Skinora.API.Outbox;
using Skinora.API.Tests.Common;
using Skinora.Fraud.Application.Account;
using Skinora.Marketplace;
using Skinora.Notifications;
using Skinora.Notifications.Domain.Entities;
using Skinora.Notifications.Infrastructure.DeliveryJobs;
using Skinora.Realtime.Application;
using Skinora.Realtime.Application.Contracts;
using Skinora.Platform.Application.Audit;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Domain;
using Skinora.Shared.Email;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Outbox;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Reputation;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration;

/// <summary>
/// Backlog <c>NotificationRetryDuplicatesRow</c> (⚠ PARA: every event takes this
/// path) — a consumer that fails halfway leaves nothing behind, on a real SQL
/// Server with the production consumers. The failure is an error (or a killed
/// session) on one SQL command; the provider clients, the hub, the job server and
/// the lock are test doubles.
/// </summary>
public sealed partial class OutboxHalfWrittenRowsTests : IntegrationTestBase
{
    static OutboxHalfWrittenRowsTests() => RegisterAllModules();

    private const string PreferenceQuery = @"FROM \[UserNotificationPreferences\]";

    private readonly User _user = Person("76561198111111555", "user555@example.test");
    private readonly User _otherUser = Person("76561198222222555", "other555@example.test");
    private readonly User _firstAdmin = Person("76561198333333555", "admin1-555@example.test");
    private readonly User _secondAdmin = Person("76561198444444555", "admin2-555@example.test");

    private static User Person(string steamId, string email) => new()
    {
        Id = Guid.NewGuid(),
        SteamId = steamId,
        SteamDisplayName = "Person " + steamId[^6..],
        Email = email,
        PreferredLanguage = "en",
    };

    protected override async Task SeedAsync(AppDbContext context)
    {
        foreach (var user in new[] { _user, _otherUser, _firstAdmin, _secondAdmin })
        {
            context.Set<User>().Add(user);
            context.Set<UserNotificationPreference>().Add(new UserNotificationPreference
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                Channel = NotificationChannel.EMAIL,
                IsEnabled = true,
                ExternalId = user.Email!,
                VerifiedAt = DateTime.UtcNow,
            });
        }

        await context.SaveChangesAsync();
    }

    private Host NewHost(string? connectionString = null) => new(connectionString ?? ConnectionString, [_firstAdmin.Id, _secondAdmin.Id]);

    private static readonly DateTime At = new(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);

    private AccountSuspendedEvent Suspended(User user) => new(Guid.NewGuid(), user.Id, "Reason", null, At);

    private static MarketplaceCapacityAlertEvent CapacityAlert() => new(
        Guid.NewGuid(), BlockchainNetwork.TRON, Enum.GetValues<MarketplaceCapacityAlertReason>()[0], null, null, At);

    // ------------------------ the three measured cases ------------------------

    [Fact]
    public async Task Marketplace_Event_Failing_Halfway_Leaves_No_Row_And_One_After_The_Retry()
    {
        await using var host = NewHost();
        await AssertNothingThenOnceAsync(
            host,
            new MarketplaceOrderCreatedEvent(Guid.NewGuid(), Guid.NewGuid(), _user.Id, "AK-47 | Redline", 30, At),
            failOnRecipient: 1,
            _user);
    }

    [Fact]
    public async Task Admin_Alert_Failing_On_The_Second_Admin_Leaves_No_Row_And_One_Each_After_The_Retry()
    {
        await using var host = NewHost();
        await AssertNothingThenOnceAsync(host, CapacityAlert(), failOnRecipient: 2, _firstAdmin, _secondAdmin);
    }

    [Fact]
    public async Task P2P_Event_Failing_Halfway_Leaves_No_Row_And_One_After_The_Retry()
    {
        await using var host = NewHost();
        await AssertNothingThenOnceAsync(host, Suspended(_user), failOnRecipient: 1, _user);
    }

    private async Task AssertNothingThenOnceAsync(
        Host host, IDomainEvent domainEvent, int failOnRecipient, params User[] recipients)
    {
        await host.PublishAsync(domainEvent);
        host.Faults.Fail(PreferenceQuery, nth: failOnRecipient);

        await host.PollAsync();

        await AssertFailedOnceAsync(domainEvent);
        var afterFailure = (Rows: (await RowsAsync()).Count, Emails: host.Emails.Count);

        host.PassBackoff();
        await host.PollAsync();

        // The duplicates first: they are what the recipient sees.
        var finished = await MessageAsync(domainEvent);
        Assert.Equal(OutboxMessageStatus.PROCESSED, finished.Status);
        AssertOneEach(recipients, await RowsAsync(), host);
        Assert.Equal((0, 0), afterFailure);

        // The finished event keeps the count of its attempts, not the traces of the failed one.
        Assert.Equal(1, finished.RetryCount);
        Assert.NotNull(finished.ProcessedAt);
        Assert.Null(finished.ErrorMessage);
        Assert.Null(finished.NextAttemptAt);
    }

    private static void AssertOneEach(User[] recipients, List<Notification> rows, Host host)
    {
        Assert.Equal(recipients.Select(r => r.Id).Order(), rows.Select(r => r.UserId).Order());
        Assert.Equal(recipients.Select(r => r.Email!).Order(), host.Emails.Order());
    }

    /// <summary>The event's own state: one attempt, its error, the next attempt after the first backoff.</summary>
    private async Task AssertFailedOnceAsync(IDomainEvent domainEvent, string error = Faults.Message)
    {
        var message = await MessageAsync(domainEvent);
        Assert.Equal(OutboxMessageStatus.FAILED, message.Status);
        Assert.Equal(1, message.RetryCount);
        Assert.Contains(error, message.ErrorMessage);
        Assert.NotNull(message.NextAttemptAt);
        Assert.Null(message.ProcessedAt);
    }

    // ------------------------ neighbours in the same poll ------------------------

    [Fact]
    public async Task A_Later_Money_Consumers_Own_Save_Does_Not_Carry_The_Half_Rows()
    {
        var transaction = await SeedPaidTransactionAsync();
        await using var host = NewHost();
        var failing = Suspended(_firstAdmin);
        var payout = Payout(transaction);
        await host.PublishAsync(failing);
        await host.PublishAsync(payout);
        host.Faults.Fail(PreferenceQuery, nth: 1);

        await host.PollAsync();

        await AssertFailedOnceAsync(failing);
        Assert.Equal(OutboxMessageStatus.PROCESSED, (await MessageAsync(payout)).Status);
        Assert.Equal(TransactionStatus.COMPLETED, await StatusAsync(transaction));
        Assert.DoesNotContain(await RowsAsync(), r => r.UserId == _firstAdmin.Id);

        host.PassBackoff();
        await host.PollAsync();
        Assert.Single(await RowsAsync(), r => r.UserId == _firstAdmin.Id);
    }

    [Fact]
    public async Task A_Payout_Event_Failing_In_Its_Notification_Completes_Once_And_Notifies_Once()
    {
        var transaction = await SeedPaidTransactionAsync();
        await using var host = NewHost();
        var payout = Payout(transaction);
        await host.PublishAsync(payout);
        // Seller, seller, buyer: the third recipient fails.
        host.Faults.Fail(PreferenceQuery, nth: 3);

        await host.PollAsync();

        await AssertFailedOnceAsync(payout);
        Assert.Equal(TransactionStatus.COMPLETED, await StatusAsync(transaction));
        Assert.Empty(await RowsAsync());

        host.PassBackoff();
        await host.PollAsync();

        Assert.Equal(OutboxMessageStatus.PROCESSED, (await MessageAsync(payout)).Status);
        Assert.Equal(
            new[]
            {
                (_user.Id, NotificationType.SELLER_PAYMENT_SENT),
                (_user.Id, NotificationType.TRANSACTION_COMPLETED),
                (_otherUser.Id, NotificationType.TRANSACTION_COMPLETED),
            }.Order(),
            (await RowsAsync()).Select(r => (r.UserId, r.Type)).Order());
        Assert.Equal(3, host.Emails.Count);
        await using var context = CreateContext();
        Assert.Equal(1, await context.Set<TransactionHistory>().CountAsync(
            h => h.TransactionId == transaction.Id && h.NewStatus == TransactionStatus.COMPLETED));
        // The money consumer ran twice and did its work once: it found the transaction completed.
        Assert.Equal(1, host.ReputationRefreshes);
        Assert.Equal(payout.EventId, (await context.OutboxMessages.AsNoTracking().SingleAsync()).Id);
    }

    [Fact]
    public async Task A_Consumer_Whose_Own_Save_Is_Refused_Fails_Alone()
    {
        await using var host = NewHost();
        var before = Suspended(_user);
        var refused = new HalfWrittenTestEvent(Guid.NewGuid(), HalfWrittenBehaviour.OwnSaveRefused, At);
        var after = Suspended(_otherUser);
        await host.PublishAsync(before);
        await host.PublishAsync(refused);
        await host.PublishAsync(after);

        await host.PollAsync();

        await AssertFailedOnceAsync(refused, "UX_ProcessedEvents_EventId_ConsumerName");
        Assert.Equal(OutboxMessageStatus.PROCESSED, (await MessageAsync(before)).Status);
        Assert.Equal(OutboxMessageStatus.PROCESSED, (await MessageAsync(after)).Status);
        AssertOneEach([_user, _otherUser], await RowsAsync(), host);
    }

    [Fact]
    public async Task An_Event_Whose_Rows_Cannot_Be_Saved_Fails_Alone()
    {
        await using var host = NewHost();
        var before = Suspended(_user);
        var unsaved = Suspended(_firstAdmin);
        var after = Suspended(_otherUser);
        await host.PublishAsync(before);
        await host.PublishAsync(unsaved);
        await host.PublishAsync(after);
        // A deadlock victim, a lost connection, a constraint: the save of these rows fails once.
        host.Faults.Fail(@"(INSERT INTO|MERGE) \[Notifications\]", nth: 1, _firstAdmin.Id);

        await host.PollAsync();

        await AssertFailedOnceAsync(unsaved);
        Assert.Equal(OutboxMessageStatus.PROCESSED, (await MessageAsync(before)).Status);
        Assert.Equal(OutboxMessageStatus.PROCESSED, (await MessageAsync(after)).Status);
        AssertOneEach([_user, _otherUser], await RowsAsync(), host);

        host.PassBackoff();
        await host.PollAsync();
        AssertOneEach([_user, _firstAdmin, _otherUser], await RowsAsync(), host);
    }

    /// <summary>
    /// A real lost connection. For a few milliseconds the dead connection can be handed out
    /// again; then the write of the failure is lost with it (the event stays PENDING, no attempt
    /// counted) and reading the next event can end the poll. What must hold either way: no event
    /// is lost, none is charged for another's connection, nobody is written to twice.
    /// </summary>
    [Fact]
    public async Task A_Session_Killed_Halfway_Loses_No_Event_And_Writes_Nobody_Twice()
    {
        // SqlClient silently reopens a session that died while idle; a lost connection is what it cannot repair.
        await using var host = NewHost(
            new SqlConnectionStringBuilder(ConnectionString) { ConnectRetryCount = 0 }.ConnectionString);
        var killed = Suspended(_user);
        var after = Suspended(_otherUser);
        await host.PublishAsync(killed);
        await host.PublishAsync(after);
        host.Faults.KillSession(PreferenceQuery, ConnectionString);

        await host.PollAsync();

        var killedState = await StateAsync(killed);
        var afterState = await StateAsync(after);
        Assert.Contains(killedState, new[] { (OutboxMessageStatus.FAILED, 1), (OutboxMessageStatus.PENDING, 0) });
        Assert.Contains(afterState, new[] { (OutboxMessageStatus.PROCESSED, 0), (OutboxMessageStatus.PENDING, 0) });
        AssertOneEach(afterState.Status == OutboxMessageStatus.PROCESSED ? [_otherUser] : [], await RowsAsync(), host);

        host.PassBackoff();
        await host.PollAsync();

        // The attempts are what the first poll recorded: the later one succeeded.
        Assert.Equal((OutboxMessageStatus.PROCESSED, killedState.RetryCount), await StateAsync(killed));
        Assert.Equal((OutboxMessageStatus.PROCESSED, 0), await StateAsync(after));
        AssertOneEach([_user, _otherUser], await RowsAsync(), host);
    }

    [Fact]
    public async Task When_The_Failure_Itself_Cannot_Be_Written_The_Event_Is_Delivered_Again_Without_Half_Rows()
    {
        await using var host = NewHost();
        var failing = Suspended(_user);
        var after = Suspended(_otherUser);
        await host.PublishAsync(failing);
        await host.PublishAsync(after);
        host.Faults.Fail(PreferenceQuery, nth: 1);
        host.Faults.Fail(@"UPDATE.*\[OutboxMessages\]", nth: 1);

        await host.PollAsync();

        var message = await MessageAsync(failing);
        Assert.Equal((OutboxMessageStatus.PENDING, 0), (message.Status, message.RetryCount));
        Assert.Equal(OutboxMessageStatus.PROCESSED, (await MessageAsync(after)).Status);
        AssertOneEach([_otherUser], await RowsAsync(), host);

        await host.PollAsync();
        AssertOneEach([_user, _otherUser], await RowsAsync(), host);
    }

    [Fact]
    public async Task When_The_Database_Is_Gone_The_Batch_Ends_And_No_Event_Is_Charged_An_Attempt()
    {
        await using var host = NewHost();
        var first = Suspended(_user);
        var unread = Suspended(_firstAdmin);
        var last = Suspended(_otherUser);
        await host.PublishAsync(first);
        await host.PublishAsync(unread);
        await host.PublishAsync(last);
        // The second event cannot be read when its turn comes.
        host.Faults.Fail(@"SELECT TOP\(1\).*FROM \[OutboxMessages\]", nth: 2);

        await host.PollAsync();

        Assert.Equal([_user.Id], host.Live);
        foreach (var waiting in new[] { unread, last })
        {
            var message = await MessageAsync(waiting);
            Assert.Equal((OutboxMessageStatus.PENDING, 0), (message.Status, message.RetryCount));
        }

        await host.PollAsync();
        AssertOneEach([_user, _firstAdmin, _otherUser], await RowsAsync(), host);
    }

    [Fact]
    public async Task The_Attempt_That_Raises_The_Admin_Alert_Leaves_No_Half_Rows_Either()
    {
        await using var host = NewHost();
        var failing = Suspended(_user);
        await host.PublishAsync(failing);
        var alertAt = new OutboxOptions().MaxRetryCount;

        for (var attempt = 1; attempt <= alertAt; attempt++)
        {
            host.Faults.Fail(PreferenceQuery, nth: 1);
            await host.PollAsync();
            Assert.Equal(attempt, (await MessageAsync(failing)).RetryCount);
            Assert.Empty(await RowsAsync());
            host.PassBackoff(attempt);
        }

        await host.PollAsync();
        AssertOneEach([_user], await RowsAsync(), host);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_The_Admin_Alert_Writes_Is_Saved_And_Its_Failure_Is_Only_Its_Own(bool alertFails)
    {
        await using var host = NewHost();
        var failing = Suspended(_user);
        var after = Suspended(_otherUser);
        await host.PublishAsync(failing);
        await host.PublishAsync(after);
        var alertAt = new OutboxOptions().MaxRetryCount;
        // One attempt short of the alert, and due before the other event.
        await using (var context = CreateContext())
        {
            await context.OutboxMessages.ExecuteUpdateAsync(u => u
                .SetProperty(m => m.Status, OutboxMessageStatus.FAILED)
                .SetProperty(m => m.ErrorMessage, "earlier failure")
                .SetProperty(m => m.RetryCount, m => m.Id == failing.EventId ? alertAt - 1 : 1)
                .SetProperty(m => m.NextAttemptAt, m => m.Id == failing.EventId ? DateTime.UtcNow.AddDays(-2) : DateTime.UtcNow.AddDays(-1)));
        }

        host.Faults.Fail(PreferenceQuery, nth: 1);
        host.OnMaxRetryAlert = async db =>
        {
            if (alertFails) throw new InvalidOperationException("the alert could not be sent");
            await new ProcessedEventStore(db).MarkAsProcessedAsync(failing.EventId, "test-alert");
        };

        await host.PollAsync();

        Assert.Equal((OutboxMessageStatus.FAILED, alertAt), await StateAsync(failing));
        Assert.Equal(alertFails ? 0 : 1, await MarksAsync(failing));
        Assert.Equal(OutboxMessageStatus.PROCESSED, (await MessageAsync(after)).Status);
        AssertOneEach([_otherUser], await RowsAsync(), host);
    }

    [Fact]
    public async Task An_Event_Reads_What_Is_Committed_Not_What_An_Earlier_Event_Tracked()
    {
        var transaction = await SeedPaidTransactionAsync(settled: false);
        await using var host = NewHost();
        await host.PublishAsync(Payout(transaction));
        await host.PublishAsync(Payout(transaction));
        // The first payout event finds no settlement clearance; it is given while the first is delivered.
        host.OnLiveMessage = async () =>
        {
            await using var other = CreateContext();
            await other.Set<Transaction>().Where(t => t.Id == transaction.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.SettlementVerifiedAt, At));
        };

        await host.PollAsync();

        Assert.Equal(TransactionStatus.COMPLETED, await StatusAsync(transaction));
    }

    // ------------------------ several consumers of one event ------------------------

    [Fact]
    public async Task A_Consumer_That_Finished_Keeps_Its_Rows_When_The_Next_One_Fails()
    {
        await using var host = NewHost();
        // The seller's consumer and the admins' consumer; the last admin fails.
        var review = new MarketplaceReviewOpenedEvent(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), _user.Id, "AK-47 | Redline",
            MarketplaceReviewReason.PRICE_ABOVE, At);
        await host.PublishAsync(review);
        host.Faults.Fail(PreferenceQuery, nth: 3);

        await host.PollAsync();

        // Its rows and its ProcessedEvents mark: whole, so nobody waits for the failing consumer.
        await AssertFailedOnceAsync(review);
        AssertOneEach([_user], await RowsAsync(), host);
        Assert.Equal(1, await MarksAsync(review));

        host.PassBackoff();
        await host.PollAsync();

        AssertOneEach([_user, _firstAdmin, _secondAdmin], await RowsAsync(), host);
        Assert.Equal(2, await MarksAsync(review));
        Assert.Equal(1, host.Live.Count(id => id == _user.Id));
    }

    [Fact]
    public async Task A_Consumer_That_Empties_The_Shared_Context_Does_Not_Lose_The_Events_Status()
    {
        await using var host = NewHost();
        var clearing = new HalfWrittenTestEvent(Guid.NewGuid(), HalfWrittenBehaviour.ClearsTheContext, At);
        await host.PublishAsync(clearing);

        await host.PollAsync();

        Assert.Equal(OutboxMessageStatus.PROCESSED, (await MessageAsync(clearing)).Status);
        Assert.Equal(1, await MarksAsync(clearing));
    }

    // ------------------------ concurrency ------------------------

    [Fact]
    public async Task Two_Dispatchers_On_The_Same_Event_Write_One_Row_And_Leave_It_Processed()
    {
        await using var first = NewHost();
        await using var second = NewHost();
        var contested = Suspended(_user);
        await first.PublishAsync(contested);
        // Both have looked at ProcessedEvents and built their rows before either saves.
        var meeting = new Barrier(2);
        first.OnLiveMessage = second.OnLiveMessage = () =>
            Task.Run(() => Assert.True(meeting.SignalAndWait(TimeSpan.FromSeconds(30)), "the two dispatchers did not meet"));

        await Task.WhenAll(first.PollAsync(), second.PollAsync());

        Assert.Equal(2, first.Live.Count + second.Live.Count);
        Assert.Equal(OutboxMessageStatus.PROCESSED, (await MessageAsync(contested)).Status);
        Assert.Equal(_user.Id, Assert.Single(await RowsAsync()).UserId);
        Assert.Equal(_user.Email, Assert.Single(first.Emails.Concat(second.Emails)));

        first.PassBackoff();
        first.OnLiveMessage = null;
        await first.PollAsync();
        Assert.Single(await RowsAsync());
    }

    [Fact]
    public async Task An_Event_Another_Dispatcher_Finished_Meanwhile_Is_Not_Marked_Failed()
    {
        await using var host = NewHost();
        var contested = Suspended(_user);
        await host.PublishAsync(contested);
        // The other dispatcher, between this one's read and its failure.
        host.OnLiveMessage = async () =>
        {
            await using var other = CreateContext();
            await other.OutboxMessages.Where(m => m.Id == contested.EventId).ExecuteUpdateAsync(u => u
                .SetProperty(m => m.Status, OutboxMessageStatus.PROCESSED)
                .SetProperty(m => m.ProcessedAt, DateTime.UtcNow));
        };
        host.Faults.Fail(PreferenceQuery, nth: 1);

        await host.PollAsync();

        var message = await MessageAsync(contested);
        Assert.Equal((OutboxMessageStatus.PROCESSED, 0), (message.Status, message.RetryCount));
        Assert.Empty(await RowsAsync());
    }

    [Fact]
    public async Task An_Event_Another_Dispatcher_Took_Earlier_In_The_Poll_Is_Not_Dispatched()
    {
        await using var host = NewHost();
        var first = Suspended(_user);
        var taken = Suspended(_otherUser);
        await host.PublishAsync(first);
        await host.PublishAsync(taken);
        // Both rows are in this poll's batch; the second is finished elsewhere while the first runs.
        host.OnLiveMessage = async () =>
        {
            await using var other = CreateContext();
            await other.OutboxMessages.Where(m => m.Id == taken.EventId).ExecuteUpdateAsync(u => u
                .SetProperty(m => m.Status, OutboxMessageStatus.PROCESSED)
                .SetProperty(m => m.ProcessedAt, DateTime.UtcNow));
        };

        await host.PollAsync();

        AssertOneEach([_user], await RowsAsync(), host);
        Assert.Equal([_user.Id], host.Live);
    }

    [Fact]
    public async Task A_Retry_Another_Dispatcher_Made_Earlier_In_The_Poll_Keeps_Its_Backoff()
    {
        await using var host = NewHost();
        var retried = Suspended(_otherUser);
        await host.PublishAsync(retried);
        host.Faults.Fail(PreferenceQuery, nth: 1);
        await host.PollAsync();
        host.PassBackoff();
        Assert.Equal([_otherUser.Id], host.Live);

        await host.PublishAsync(Suspended(_user));
        host.OnLiveMessage = async () =>
        {
            await using var other = CreateContext();
            await other.OutboxMessages.Where(m => m.Id == retried.EventId).ExecuteUpdateAsync(u => u
                .SetProperty(m => m.RetryCount, 2)
                .SetProperty(m => m.NextAttemptAt, DateTime.UtcNow.AddHours(1)));
        };
        await host.PollAsync();

        Assert.Equal([_otherUser.Id, _user.Id], host.Live);
        Assert.Equal(2, (await MessageAsync(retried)).RetryCount);
    }

    // ------------------------ what leaves before the save ------------------------

    [Fact]
    public async Task Failed_Attempt_Queues_No_Delivery_Job_But_Its_Live_Message_Has_Gone()
    {
        // Backlog NotificationLiveMessageBeforeCommit: the hub message is sent while the row is
        // only tracked, so a failed attempt is seen once live and again on the retry.
        await using var host = NewHost();
        await host.PublishAsync(Suspended(_user));
        host.Faults.Fail(PreferenceQuery, nth: 1);

        await host.PollAsync(runDeliveries: false);
        Assert.Equal(0, host.QueuedDeliveries);
        Assert.Single(host.Live);

        host.PassBackoff();
        await host.PollAsync(runDeliveries: false);
        Assert.Equal(1, host.QueuedDeliveries);
        Assert.Equal(2, host.Live.Count);
    }

    // ------------------------ helpers ------------------------

    private static PayoutCompletedEvent Payout(Transaction transaction) =>
        new(Guid.NewGuid(), transaction.Id, "tx-555", 49m, At);

    private async Task<Transaction> SeedPaidTransactionAsync(bool settled = true)
    {
        var transaction = NewTransaction(_user.Id, TransactionStatus.ITEM_DELIVERED, BlockchainNetwork.TRON);
        transaction.BuyerId = _otherUser.Id;
        transaction.SettlementVerifiedAt = settled ? At : null;
        await using var context = CreateContext();
        context.Set<Transaction>().Add(transaction);
        await context.SaveChangesAsync();
        return transaction;
    }

    private async Task<TransactionStatus> StatusAsync(Transaction transaction)
    {
        await using var context = CreateContext();
        return (await context.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == transaction.Id)).Status;
    }

    private async Task<OutboxMessage> MessageAsync(IDomainEvent domainEvent)
    {
        await using var context = CreateContext();
        return await context.OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == domainEvent.EventId);
    }

    private async Task<(OutboxMessageStatus Status, int RetryCount)> StateAsync(IDomainEvent domainEvent)
    {
        var message = await MessageAsync(domainEvent);
        return (message.Status, message.RetryCount);
    }

    private async Task<List<Notification>> RowsAsync()
    {
        await using var context = CreateContext();
        return await context.Set<Notification>().AsNoTracking().ToListAsync();
    }

    private async Task<int> MarksAsync(IDomainEvent domainEvent)
    {
        await using var context = CreateContext();
        return await context.ProcessedEvents.CountAsync(p => p.EventId == domainEvent.EventId);
    }

    /// <summary>One backend instance: the outbox and notification wiring of production.</summary>
    private sealed class Host : IAsyncDisposable
    {
        private readonly ServiceProvider _services;
        private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
        private readonly CapturedJobs _jobs = new();
        private readonly RecordingEmail _email = new();

        public Host(string connectionString, Guid[] adminIds)
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Resend:Provider"] = "resend",
                ["Resend:ApiKey"] = "re_" + new string('x', 20),
                ["Resend:WebhookSigningSecret"] = "whsec_" + new string('x', 20),
                ["Resend:FromAddress"] = "noreply@example.test",
            }).Build();

            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(configuration);
            services.AddLogging();
            services.AddSingleton<TimeProvider>(_clock);
            services.AddDbContext<AppDbContext>(o => o.UseSqlServer(connectionString).AddInterceptors(Faults));
            services.AddSingleton(Shared.Notifications.NotificationChannelAvailability.FromConfiguration(k => configuration[k]));
            services.AddSingleton<Shared.Notifications.INotificationChannelAvailability>(
                sp => sp.GetRequiredService<Shared.Notifications.NotificationChannelAvailability>());

            // The order of Program.cs: the money consumers are registered before the scanned ones.
            services.AddNotificationsModule(configuration);
            var reputation = new Mock<ITransactionReputationRefresher>();
            reputation.Setup(r => r.RefreshAsync(
                    It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback(() => ReputationRefreshes++)
                .Returns(Task.CompletedTask);
            services.AddSingleton(reputation.Object);
            services.AddScoped<INotificationHandler<PayoutCompletedEvent>, PayoutCompletedConsumer>();
            services.AddSingleton<IChargedGasFeeResolver>(Refunds);
            services.AddSingleton<IRefundDecisionService>(Refunds);
            services.AddScoped<IAuditLogger, AuditLogger>();
            services.AddScoped<IRefundBlockedAlertService, RefundBlockedAlertService>();
            services.AddScoped<INotificationHandler<PaymentRefundToBuyerRequestedEvent>, PaymentRefundToBuyerConsumer>();
            services.AddScoped<INotificationHandler<HalfWrittenTestEvent>, FinishingTestConsumer>();
            services.AddScoped<INotificationHandler<HalfWrittenTestEvent>, MisbehavingTestConsumer>();
            // The scan also finds the marketplace's consumer of a suspension (T191).
            services.AddMarketplaceModule();
            services.AddScoped<IFlaggedAccountsQuery, FlaggedAccountsQuery>();
            services.AddOutboxModule(configuration);

            services.Replace(ServiceDescriptor.Singleton<IDistributedLockProvider, InMemoryDistributedLockProvider>());
            services.Replace(ServiceDescriptor.Scoped<IOutboxAdminAlertSink>(
                sp => new TestAlertSink(this, sp.GetRequiredService<AppDbContext>())));
            services.AddSingleton<IBackgroundJobScheduler>(_jobs);
            services.AddSingleton<INotificationRealtimePublisher>(new RecordingHub(this));
            services.AddSingleton(Mock.Of<ITransactionRealtimePublisher>());
            services.AddSingleton<IResendEmailClient>(_email);
            services.AddSingleton<IAdminRecipientResolver>(new Admins(adminIds));
            _services = services.BuildServiceProvider();
        }

        public Faults Faults { get; } = new();
        public TestRefundDecision Refunds { get; } = new();
        public Func<Task>? OnLiveMessage { get; set; }
        public Func<AppDbContext, Task>? OnMaxRetryAlert { get; set; }
        public int ReputationRefreshes { get; private set; }
        public ConcurrentQueue<Guid> Live { get; } = new();
        public IReadOnlyCollection<string> Emails => _email.Recipients;
        public int QueuedDeliveries => _jobs.Deliveries.Count;

        public async Task PublishAsync(IDomainEvent domainEvent)
        {
            await using var scope = _services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IOutboxService>().PublishAsync(domainEvent);
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync();
        }

        public async Task PollAsync(bool runDeliveries = true)
        {
            await using (var scope = _services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>().ProcessAndRescheduleAsync();
            if (!runDeliveries) return;

            while (_jobs.Deliveries.TryDequeue(out var deliveryId))
            {
                await using var scope = _services.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<NotificationDeliveryJob>()
                    .RunAsync(deliveryId, 1, CancellationToken.None);
            }
        }

        public void PassBackoff(int attempts = 1) => _clock.Advance(OutboxDispatcher.RetryDelay(new OutboxOptions(), attempts));

        public ValueTask DisposeAsync() => _services.DisposeAsync();
    }

    /// <summary>Breaks the n-th matching SQL command, once.</summary>
    private sealed class Faults : DbCommandInterceptor
    {
        public const string Message = "test fault: the database did not answer";

        private sealed class Rule
        {
            public required Func<DbCommand, bool> Matches { get; init; }
            public required Func<DbCommand, Task> Break { get; init; }
            public int Remaining { get; set; }
        }

        private readonly List<Rule> _rules = [];

        public void Fail(string pattern, int nth, Guid? parameter = null) =>
            Add(pattern, nth, parameter, _ => throw new TimeoutException(Message));

        /// <summary>Ends the command's own session on the server; the command then meets a dead connection.</summary>
        public void KillSession(string pattern, string connectionString) =>
            Add(pattern, 1, null, async command =>
            {
                await using var killer = new SqlConnection(
                    new SqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
                await killer.OpenAsync();
                await using var kill = killer.CreateCommand();
                var session = ((SqlConnection)command.Connection!).ServerProcessId;
                kill.CommandText = $"KILL {session}";
                await kill.ExecuteNonQueryAsync();
                // KILL returns before the session has ended; until then the command would still be answered.
                kill.CommandText = $"SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE session_id = {session}";
                for (var i = 0; i < 100 && (int)(await kill.ExecuteScalarAsync())! > 0; i++) await Task.Delay(20);
            });

        private void Add(string pattern, int nth, Guid? parameter, Func<DbCommand, Task> @break)
        {
            lock (_rules)
            {
                _rules.Add(new Rule
                {
                    Matches = command => Regex.IsMatch(command.CommandText, pattern, RegexOptions.Singleline)
                        && (parameter is null || command.Parameters.Cast<DbParameter>().Any(p => p.Value is Guid id && id == parameter)),
                    Break = @break,
                    Remaining = nth,
                });
            }
        }

        private async Task ApplyAsync(DbCommand command)
        {
            Rule? due = null;
            lock (_rules)
            {
                foreach (var rule in _rules.Where(r => r.Remaining > 0 && r.Matches(command)))
                {
                    if (--rule.Remaining == 0) due ??= rule;
                }
            }

            if (due is not null) await due.Break(command);
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await ApplyAsync(command);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await ApplyAsync(command);
            return result;
        }
    }

    private sealed class TestAlertSink(Host host, AppDbContext db) : IOutboxAdminAlertSink
    {
        public Task RaiseMaxRetryExceededAsync(OutboxMessage message, CancellationToken cancellationToken = default) =>
            host.OnMaxRetryAlert?.Invoke(db) ?? Task.CompletedTask;
    }

    private sealed class Admins(Guid[] ids) : IAdminRecipientResolver
    {
        public Task<IReadOnlyList<Guid>> GetAdminUserIdsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>(ids);
    }

    private sealed class RecordingEmail : IResendEmailClient
    {
        public ConcurrentQueue<string> Recipients { get; } = new();

        public Task<ResendSendEmailResult> SendAsync(ResendSendEmailRequest request, CancellationToken cancellationToken)
        {
            Recipients.Enqueue(request.ToAddress);
            return Task.FromResult(new ResendSendEmailResult("test-message"));
        }
    }

    private sealed class RecordingHub(Host host) : INotificationRealtimePublisher
    {
        public async Task PublishNewNotificationAsync(Guid userId, NotificationRealtimePayloads.NewNotification payload, CancellationToken cancellationToken)
        {
            host.Live.Enqueue(userId);
            if (host.OnLiveMessage is { } callback) await callback();
        }

        public Task PublishUnreadCountChangedAsync(Guid userId, NotificationRealtimePayloads.UnreadCountChanged payload, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task PublishTelegramConnectedAsync(Guid userId, NotificationRealtimePayloads.TelegramConnected payload, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task PublishDiscordConnectedAsync(Guid userId, NotificationRealtimePayloads.DiscordConnected payload, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task PublishMaintenanceStatusChangedAsync(NotificationRealtimePayloads.MaintenanceStatusChanged payload, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task PublishAdminReconciliationMismatchAsync(NotificationRealtimePayloads.AdminReconciliationMismatch payload, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task PublishAdminHotWalletThresholdBreachedAsync(NotificationRealtimePayloads.AdminHotWalletThresholdBreached payload, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class CapturedJobs : IBackgroundJobScheduler
    {
        public ConcurrentQueue<Guid> Deliveries { get; } = new();

        public string Enqueue<T>(Expression<Action<T>> methodCall)
        {
            if (methodCall.Body is MethodCallExpression call && typeof(T) == typeof(NotificationDeliveryJob))
                Deliveries.Enqueue((Guid)Expression.Lambda(call.Arguments[0]).Compile().DynamicInvoke()!);
            return Guid.NewGuid().ToString("N");
        }

        public string Schedule<T>(Expression<Action<T>> methodCall, TimeSpan delay) => Guid.NewGuid().ToString("N");
        public bool Delete(string jobId) => true;
        public void AddOrUpdateRecurring<T>(string jobId, Expression<Action<T>> methodCall, string cronExpression) { }
    }

    // ------------------------ test event ------------------------

    private enum HalfWrittenBehaviour
    {
        OwnSaveRefused,
        ClearsTheContext,
    }

    private sealed record HalfWrittenTestEvent(Guid EventId, HalfWrittenBehaviour Behaviour, DateTime OccurredAt) : IDomainEvent;

    /// <summary>Finishes: writes its mark and leaves the save to the dispatcher.</summary>
    private sealed class FinishingTestConsumer(IProcessedEventStore processed) : INotificationHandler<HalfWrittenTestEvent>
    {
        public async Task Handle(HalfWrittenTestEvent notification, CancellationToken cancellationToken)
        {
            if (!await processed.ExistsAsync(notification.EventId, "finishing", cancellationToken))
                await processed.MarkAsProcessedAsync(notification.EventId, "finishing", cancellationToken);
        }
    }

    private sealed class MisbehavingTestConsumer(AppDbContext db, IProcessedEventStore processed)
        : INotificationHandler<HalfWrittenTestEvent>
    {
        public async Task Handle(HalfWrittenTestEvent notification, CancellationToken cancellationToken)
        {
            if (notification.Behaviour == HalfWrittenBehaviour.ClearsTheContext)
            {
                db.ChangeTracker.Clear();
                return;
            }

            // Like a money consumer that saves for itself: the database refuses the second row.
            await processed.MarkAsProcessedAsync(notification.EventId, "twice", cancellationToken);
            await processed.MarkAsProcessedAsync(notification.EventId, "twice", cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}
