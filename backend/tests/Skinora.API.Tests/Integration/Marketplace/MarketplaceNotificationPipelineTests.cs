using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Net;
using MediatR;
using Medallion.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Skinora.API.Outbox;
using Skinora.API.Tests.Common;
using Skinora.Notifications;
using Skinora.Notifications.Application.Inbox;
using Skinora.Notifications.Application.Notifications;
using Skinora.Notifications.Domain.Entities;
using Skinora.Notifications.Infrastructure.DeliveryJobs;
using Skinora.Notifications.Tests.TestSupport;
using Skinora.Realtime.Application;
using Skinora.Realtime.Application.Contracts;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Domain;
using Skinora.Shared.Email;
using Skinora.Shared.Enums;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Outbox;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Shared.Telegram;
using Skinora.Shared.Tests.Integration;
using Skinora.Users.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;
using Sample = Skinora.Notifications.Tests.TestSupport.MarketplaceEventSamples.Sample;

namespace Skinora.API.Tests.Integration.Marketplace;

/// <summary>
/// T183 — marketplace events from the producer to the recipient on a real SQL
/// Server: outbox row → dispatcher → consumer → notification row, live message,
/// e-mail and Telegram. Everything is the production wiring except the two provider
/// clients, the SignalR hub, the job server and the lock.
/// </summary>
public sealed class MarketplaceNotificationPipelineTests : IntegrationTestBase
{
    static MarketplaceNotificationPipelineTests() => RegisterAllModules();

    private readonly User _seller = Person("76561198111111183", "SellerDisplayName183", "seller183@example.test", "183111", "SELLERTOK");
    private readonly User _buyer = Person("76561198222222183", "BuyerDisplayName183", "buyer183@example.test", "183222", "BUYERTOK");
    private readonly User _admin = Person("76561198333333183", "AdminDisplayName183", "admin183@example.test", "183333", "ADMINTOK");

    private static User Person(string steamId, string name, string email, string partner, string token) => new()
    {
        Id = Guid.NewGuid(),
        SteamId = steamId,
        SteamDisplayName = name,
        SteamAvatarUrl = $"https://avatars.example.test/{name}.jpg",
        Email = email,
        PreferredLanguage = "tr",
        SteamTradePartner = partner,
        SteamTradeAccessToken = token,
        SteamTradeUrl = $"https://steamcommunity.com/tradeoffer/new/?partner={partner}&token={token}",
    };

    private static string ChatId(User user) => "9" + user.SteamTradePartner;

    protected override async Task SeedAsync(AppDbContext context)
    {
        context.Set<User>().AddRange(_seller, _buyer, _admin);
        foreach (var user in new[] { _seller, _buyer, _admin })
        {
            context.Set<UserNotificationPreference>().AddRange(
                Preference(user, NotificationChannel.EMAIL, user.Email!),
                Preference(user, NotificationChannel.TELEGRAM, ChatId(user)));
        }

        await context.SaveChangesAsync();

        static UserNotificationPreference Preference(User user, NotificationChannel channel, string externalId) => new()
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Channel = channel,
            IsEnabled = true,
            ExternalId = externalId,
            VerifiedAt = DateTime.UtcNow,
        };
    }

    private IReadOnlyList<Sample> Samples() => MarketplaceEventSamples.All(_seller.Id, _buyer.Id);

    /// <summary>Everything that identifies a person, plus the account-state hints a publisher might add.</summary>
    private static string[] IdentityOf(User user) =>
    [
        user.SteamId, user.SteamDisplayName, user.Id.ToString("D"), user.Id.ToString("N"), user.Email!,
        user.SteamTradePartner!, user.SteamTradeAccessToken!, user.SteamAvatarUrl!, .. MarketplaceEventSamples.Forbidden,
    ];

    [Fact]
    [Trait("Category", "Integration")]
    public async Task EveryEvent_TravelsThroughTheOutbox_ToRowLiveMessageEmailAndTelegram()
    {
        await using var host = new PipelineHost(ConnectionString, _admin.Id);

        foreach (var sample in Samples())
        {
            var result = await host.PublishAndDeliverAsync(sample.Event);

            var expected = Expected(sample);
            Assert.Equal(expected.Order(), result.Rows.Select(r => (r.UserId, r.Type)).Order());
            Assert.Equal(expected.Count, result.Live.Count);
            Assert.Equal(expected.Count, result.Emails.Count);
            Assert.Equal(expected.Count, result.Telegrams.Count);

            foreach (var row in result.Rows)
            {
                var live = result.Live.Single(l => l.UserId == row.UserId).Payload;
                Assert.Equal(row.Id, live.Id);
                Assert.Equal(row.Title, live.Message);
                var user = new[] { _seller, _buyer, _admin }.Single(u => u.Id == row.UserId);
                Assert.Equal(row.Title, result.Emails.Single(e => e.ToAddress == user.Email).Subject);
                Assert.Single(result.Telegrams, t => t.ChatId == ChatId(user));
            }
        }

        await using var check = CreateContext();
        Assert.Equal(0, await check.OutboxMessages.CountAsync(m => m.Status != OutboxMessageStatus.PROCESSED));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task BeforeApproval_NoSurfaceCarriesTheOtherParty()
    {
        await using var host = new PipelineHost(ConnectionString, _admin.Id);

        foreach (var sample in Samples().Where(s => s is { BeforeApproval: true, UserType: not null }))
        {
            var recipient = sample.ToBuyer ? _buyer : _seller;
            var hidden = IdentityOf(sample.ToBuyer ? _seller : _buyer);

            var result = await host.PublishAndDeliverAsync(sample.Event);

            // 1 — template parameters (and the sentences' own parameters).
            var request = Assert.Single(result.Requests, r => r.UserId == recipient.Id);
            Clean("parameters", request.Parameters.SelectMany(p => new[] { p.Key, p.Value })
                .Concat(request.Phrases.Values.SelectMany(p => p)
                    .SelectMany(p => (p.Parameters ?? new Dictionary<string, string>()).SelectMany(x => new[] { x.Key, x.Value }).Append(p.Key))));
            Assert.Null(request.TransactionId);

            // 2 — the stored notification, every column.
            var row = Assert.Single(result.Rows, r => r.UserId == recipient.Id);
            Clean("row", typeof(Notification).GetProperties()
                .Where(p => p.Name is not nameof(Notification.UserId))
                .Select(p => p.GetValue(row)?.ToString()));

            // 3 — e-mail: address, subject, both bodies, tags.
            var email = Assert.Single(result.Emails, e => e.ToAddress == recipient.Email);
            Clean("email", [email.Subject, email.HtmlBody, WebUtility.HtmlDecode(email.HtmlBody), email.TextBody,
                .. (email.Tags ?? new Dictionary<string, string>()).Values]);

            // 4 — Telegram, with and without the Markdown escapes.
            var telegram = Assert.Single(result.Telegrams, t => t.ChatId == ChatId(recipient));
            Clean("telegram", [telegram.Text, telegram.Text.Replace("\\", string.Empty)]);

            // 5 — live message.
            var live = Assert.Single(result.Live, l => l.UserId == recipient.Id);
            Clean("live", [live.Payload.ToString()]);

            // Nobody but the recipient (and admins) hears about it.
            Assert.DoesNotContain(result.Rows, r => r.UserId == (sample.ToBuyer ? _seller.Id : _buyer.Id));

            void Clean(string surface, IEnumerable<string?> texts)
            {
                foreach (var text in texts.OfType<string>())
                {
                    foreach (var secret in hidden)
                        Assert.False(text.Contains(secret, StringComparison.OrdinalIgnoreCase), $"{sample.Name}/{surface} carries '{secret}': {text}");
                }
            }
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AccountRestrictedSeller_IsIndistinguishable_OnEverySurface()
    {
        await using var host = new PipelineHost(ConnectionString, _admin.Id);

        var ordinary = await SurfacesAsync($"closed-{MarketplaceOrderCloseReason.SELLER_LIMIT_REACHED}");
        var restricted = await SurfacesAsync("closed-ACCOUNT_RESTRICTED-SELLER");

        Assert.Equal(ordinary, restricted);
        Assert.Contains("Satıcı şu an satış yapamıyor.", ordinary["row"]);

        async Task<Dictionary<string, string>> SurfacesAsync(string name)
        {
            var result = await host.PublishAndDeliverAsync(Samples().Single(s => s.Name == name).Event);
            var request = result.Requests.Single();
            var row = result.Rows.Single();
            var email = result.Emails.Single();
            var live = result.Live.Single().Payload;
            return new Dictionary<string, string>
            {
                ["parameters"] = string.Join("|", request.Parameters.Select(p => $"{p.Key}={p.Value}")
                    .Concat(request.Phrases.SelectMany(p => p.Value.Select(x =>
                        $"{p.Key}:{x.Key}({string.Join(",", x.Parameters ?? new Dictionary<string, string>())})")))),
                ["row"] = $"{row.Type}|{row.Title}|{row.Body}|{row.TransactionId}|{row.FlagId}",
                ["email"] = $"{email.Subject}|{email.HtmlBody}|{email.TextBody}|{string.Join(",", email.Tags ?? new Dictionary<string, string>())}",
                ["telegram"] = result.Telegrams.Single().Text,
                ["live"] = $"{live.Type}|{live.Message}|{live.TargetType}",
            };
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task OrderTarget_IsStored_AndTheInboxReturnsIt()
    {
        await using var host = new PipelineHost(ConnectionString, _admin.Id);

        foreach (var sample in Samples().Where(s => s.UserType is not null || s.AdminType is not null))
        {
            var result = await host.PublishAndDeliverAsync(sample.Event);
            var orderId = (Guid?)sample.Event.GetType().GetProperty("OrderId")?.GetValue(sample.Event);

            await using var context = CreateContext();
            var inbox = new NotificationInboxService(context, new RecordingRealtime());
            foreach (var row in result.Rows)
            {
                Assert.Equal(orderId, row.MarketplaceOrderId);
                var item = (await inbox.ListAsync(row.UserId, 1, 100, CancellationToken.None)).Items.Single(i => i.Id == row.Id);
                var live = result.Live.Single(l => l.Payload.Id == row.Id).Payload;
                Assert.Equal((item.TargetType, item.TargetId), (live.TargetType, live.TargetId));
                Assert.StartsWith("market-", item.TargetType);
                Assert.Equal(orderId, item.TargetId);
            }
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task SameEvent_DeliveredAgain_CreatesNothingNew()
    {
        await using var host = new PipelineHost(ConnectionString, _admin.Id);

        foreach (var sample in OnePerEvent())
        {
            var first = await host.PublishAndDeliverAsync(sample.Event);
            Assert.NotEmpty(first.Rows);

            var second = await host.RedeliverAsync(sample.Event);

            Assert.Empty(second.Rows);
            Assert.Empty(second.Live);
            Assert.Empty(second.Emails);
            Assert.Empty(second.Telegrams);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task SameEvent_ConsumedByTwoWorkersAtOnce_CreatesOneNotification()
    {
        await using var host = new PipelineHost(ConnectionString, _admin.Id);

        foreach (var sample in OnePerEvent())
        {
            host.Reset();
            await using var first = host.Services.CreateAsyncScope();
            await using var second = host.Services.CreateAsyncScope();

            // Both look at ProcessedEvents before either commits, so both build
            // their rows: the race the "already processed" check cannot see.
            await first.ServiceProvider.GetRequiredService<IPublisher>().Publish((object)sample.Event);
            await second.ServiceProvider.GetRequiredService<IPublisher>().Publish((object)sample.Event);
            Assert.Equal(2 * Expected(sample).Count, host.Requests.Count);

            var outcomes = await Task.WhenAll(SaveAsync(first), SaveAsync(second));

            Assert.Single(outcomes, saved => saved);
            await host.RunDeliveryJobsAsync();
            var rows = await host.RowsAsync();
            Assert.Equal(Expected(sample).Order(), rows.Select(r => (r.UserId, r.Type)).Order());
            Assert.Equal(rows.Count, host.Emails.Count);
            Assert.Equal(rows.Count, host.Telegrams.Count);

            await using var check = CreateContext();
            Assert.Equal(rows.Count * 2, await check.Set<NotificationDelivery>().CountAsync(d => rows.Select(r => r.Id).Contains(d.NotificationId)));
        }

        static async Task<bool> SaveAsync(AsyncServiceScope scope)
        {
            try
            {
                await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync();
                return true;
            }
            catch (DbUpdateException ex) when (ex.InnerException!.Message.Contains("UX_ProcessedEvents_EventId_ConsumerName"))
            {
                return false;
            }
            catch (Exception ex) when (DeadlockRetry.IsDeadlockVictim(ex))
            {
                // SQL Server may end the same race by picking a victim. Its rows are
                // rolled back and the outbox delivers the event again, as after the index error.
                return false;
            }
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Logs_CarryNoSteamIdNameOrMessageText()
    {
        await using var host = new PipelineHost(ConnectionString, _admin.Id);

        foreach (var sample in Samples())
            await host.PublishAndDeliverAsync(sample.Event);

        // Written for real, or the scan would prove nothing.
        Assert.Contains(host.Logs, l => l.Contains("Notification dispatched"));
        var secrets = new[] { _seller, _buyer, _admin }
            .SelectMany(u => new[] { u.SteamId, u.SteamDisplayName, u.Email!, u.SteamTradeAccessToken!, ChatId(u) })
            .Concat([MarketplaceEventSamples.ItemName, MarketplaceEventSamples.StaffNote, .. MarketplaceEventSamples.Forbidden]);
        foreach (var secret in secrets)
            Assert.DoesNotContain(host.Logs, l => l.Contains(secret, StringComparison.OrdinalIgnoreCase));
    }

    private List<(Guid, NotificationType)> Expected(Sample sample)
    {
        var expected = new List<(Guid, NotificationType)>();
        if (sample.UserType is { } userType)
            expected.Add((sample.ToBuyer ? _buyer.Id : _seller.Id, userType));
        if (sample.AdminType is { } adminType)
            expected.Add((_admin.Id, adminType));
        return expected;
    }

    private IEnumerable<Sample> OnePerEvent()
    {
        var samples = Samples().Where(s => s.UserType is not null || s.AdminType is not null)
            .GroupBy(s => s.Event.GetType()).Select(g => g.First()).ToList();
        Assert.Equal(10, samples.Count);
        return samples;
    }

    private sealed record Delivered(
        List<NotificationRequest> Requests,
        List<Notification> Rows,
        List<(Guid UserId, NotificationRealtimePayloads.NewNotification Payload)> Live,
        List<ResendSendEmailRequest> Emails,
        List<TelegramSendMessageRequest> Telegrams);

    private sealed class PipelineHost : IAsyncDisposable
    {
        private readonly RecordingRealtime _realtime = new();
        private readonly CapturedJobs _jobs = new();
        private readonly CapturedLogs _logs = new();
        private readonly RecordingProviders _providers = new();
        private readonly HashSet<Guid> _seen = [];

        public PipelineHost(string connectionString, Guid adminId)
        {
            // Both external channels in their real mode, so the production
            // handlers (HTML wrapper, Markdown escaping) run; the keys are filler.
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Resend:Provider"] = "resend",
                ["Resend:ApiKey"] = "re_" + new string('x', 20),
                ["Resend:WebhookSigningSecret"] = "whsec_" + new string('x', 20),
                ["Resend:FromAddress"] = "noreply@example.test",
                ["Telegram:Provider"] = "telegram",
                ["Telegram:BotToken"] = "12345678:" + new string('x', 35),
                ["Telegram:WebhookSecretToken"] = new string('x', 20),
                ["Telegram:BotUsername"] = "example_bot",
                ["Telegram:BotUrl"] = "https://t.me/example_bot",
            }).Build();

            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(configuration);
            services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(_logs)
                .AddFilter("Microsoft", LogLevel.Warning));
            services.AddDbContext<AppDbContext>(o => o.UseSqlServer(connectionString));
            services.AddSingleton(Shared.Notifications.NotificationChannelAvailability.FromConfiguration(k => configuration[k]));
            services.AddSingleton<Shared.Notifications.INotificationChannelAvailability>(
                sp => sp.GetRequiredService<Shared.Notifications.NotificationChannelAvailability>());
            services.AddNotificationsModule(configuration);
            services.AddOutboxModule(configuration);

            services.Replace(ServiceDescriptor.Singleton<IDistributedLockProvider, InMemoryDistributedLockProvider>());
            services.AddSingleton<IBackgroundJobScheduler>(_jobs);
            services.AddSingleton<INotificationRealtimePublisher>(_realtime);
            services.AddSingleton<IResendEmailClient>(_providers);
            services.AddSingleton<ITelegramBotClient>(_providers);
            services.AddSingleton<ITelegramRateLimiter>(_providers);
            services.AddSingleton<IAdminRecipientResolver>(new OneAdmin(adminId));
            services.Replace(ServiceDescriptor.Scoped<INotificationDispatcher>(sp => new SpyDispatcher(
                ActivatorUtilities.CreateInstance<NotificationDispatcher>(sp), Requests)));

            Services = services.BuildServiceProvider();
        }

        public ServiceProvider Services { get; }
        public ConcurrentQueue<NotificationRequest> Requests { get; } = new();
        public ConcurrentQueue<ResendSendEmailRequest> Emails => _providers.Emails;
        public ConcurrentQueue<TelegramSendMessageRequest> Telegrams => _providers.Telegrams;
        public IEnumerable<string> Logs => _logs.Lines;

        public void Reset()
        {
            Requests.Clear();
            Emails.Clear();
            Telegrams.Clear();
            _realtime.New.Clear();
        }

        /// <summary>The producer's side: one row in the producer's own save, then the dispatcher.</summary>
        public async Task<Delivered> PublishAndDeliverAsync(IDomainEvent domainEvent)
        {
            Reset();
            await using (var scope = Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<IOutboxService>().PublishAsync(domainEvent);
                await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync();
            }

            await using (var scope = Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>().ProcessAndRescheduleAsync();

            return await CollectAsync();
        }

        /// <summary>The same outbox row handed out a second time (a crash before its status was saved).</summary>
        public async Task<Delivered> RedeliverAsync(IDomainEvent domainEvent)
        {
            Reset();
            await using (var scope = Services.CreateAsyncScope())
            {
                var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var row = await context.OutboxMessages.SingleAsync(m => m.Id == domainEvent.EventId);
                row.Status = OutboxMessageStatus.PENDING;
                row.ProcessedAt = null;
                await context.SaveChangesAsync();
            }

            await using (var scope = Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>().ProcessAndRescheduleAsync();

            return await CollectAsync();
        }

        public async Task RunDeliveryJobsAsync()
        {
            while (_jobs.Deliveries.TryDequeue(out var deliveryId))
            {
                await using var scope = Services.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<NotificationDeliveryJob>()
                    .RunAsync(deliveryId, 1, CancellationToken.None);
            }
        }

        public async Task<List<Notification>> RowsAsync()
        {
            await using var scope = Services.CreateAsyncScope();
            var all = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
                .Set<Notification>().AsNoTracking().ToListAsync();
            return all.Where(n => _seen.Add(n.Id)).ToList();
        }

        private async Task<Delivered> CollectAsync()
        {
            await RunDeliveryJobsAsync();
            return new Delivered([.. Requests], await RowsAsync(), [.. _realtime.New], [.. Emails], [.. Telegrams]);
        }

        public ValueTask DisposeAsync() => Services.DisposeAsync();
    }

    private sealed class SpyDispatcher(INotificationDispatcher inner, ConcurrentQueue<NotificationRequest> requests)
        : INotificationDispatcher
    {
        public Task DispatchAsync(NotificationRequest request, CancellationToken cancellationToken)
        {
            requests.Enqueue(request);
            return inner.DispatchAsync(request, cancellationToken);
        }
    }

    private sealed class OneAdmin(Guid adminId) : IAdminRecipientResolver
    {
        public Task<IReadOnlyList<Guid>> GetAdminUserIdsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>([adminId]);
    }

    private sealed class RecordingProviders : IResendEmailClient, ITelegramBotClient, ITelegramRateLimiter
    {
        public ConcurrentQueue<ResendSendEmailRequest> Emails { get; } = new();
        public ConcurrentQueue<TelegramSendMessageRequest> Telegrams { get; } = new();

        public Task<ResendSendEmailResult> SendAsync(ResendSendEmailRequest request, CancellationToken cancellationToken)
        {
            Emails.Enqueue(request);
            return Task.FromResult(new ResendSendEmailResult("test-message"));
        }

        public Task<TelegramSendMessageResult> SendMessageAsync(TelegramSendMessageRequest request, CancellationToken cancellationToken)
        {
            Telegrams.Enqueue(request);
            return Task.FromResult(new TelegramSendMessageResult(1));
        }

        public Task SetWebhookAsync(TelegramSetWebhookRequest request, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task WaitAsync(string chatId, CancellationToken cancellationToken) => Task.CompletedTask;
        public void RegisterRetryAfter(string chatId, int seconds) { }
    }

    private sealed class RecordingRealtime : INotificationRealtimePublisher
    {
        public ConcurrentQueue<(Guid UserId, NotificationRealtimePayloads.NewNotification Payload)> New { get; } = new();

        public Task PublishNewNotificationAsync(Guid userId, NotificationRealtimePayloads.NewNotification payload, CancellationToken cancellationToken)
        {
            New.Enqueue((userId, payload));
            return Task.CompletedTask;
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

    private sealed class CapturedLogs : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Enqueue(formatter(state, exception) + exception);
        public void Dispose() { }
    }
}
