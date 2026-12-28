using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Transactions.Application.Webhooks;
using Skinora.Transactions.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T176 (⚠ PARA) — <c>T176_PaymentOutcome</c> geçişinin dolu veritabanında
/// provası (05 §12.12): geçişten önce sonuçlanmış hiçbir ödeme ikinci kez iade
/// edilmez, tutulduğu için hiç işlenmemiş ödeme kaybolmaz, kaynağı bilinmeyen
/// iade tahmin edilmez.
/// </summary>
public class PaymentOutcomeMigrationRehearsalTests : PaymentOutcomeScenario
{
    private const string ReviewReason = "T176_MIGRATION_REVIEW";

    private readonly Dictionary<Guid, (PaymentOutcome? Outcome, string Why)> _outcomes = [];
    private readonly Dictionary<Guid, (Guid? Source, string Why)> _sources = [];
    private readonly HashSet<Guid> _reported = [];

    [Fact]
    public async Task Up_Settles_Old_Payments_Reports_What_It_Cannot_Know_And_Nothing_Is_Refunded_Twice()
    {
        var exact = await SeedPaidAsync();
        await PaymentAsync(exact, Expected, -30, PaymentOutcome.ACCEPTED);

        // Fazlası iade edilmiş, süren işlem.
        var over = await SeedPaidAsync();
        await RefundAsync(over, BlockchainTransactionType.EXCESS_REFUND, 9m, -29,
            await PaymentAsync(over, 60m, -30, PaymentOutcome.ACCEPTED));

        // İki eşit eksik ödeme (iadeleri kendi zamanlarından ayrılır), sonra tamı.
        var partials = await SeedPaidAsync();
        await RefundAsync(partials, BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, 20m, -49,
            await PaymentAsync(partials, 20m, -50, PaymentOutcome.REFUND_QUEUED));
        await RefundAsync(partials, BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, 20m, -39,
            await PaymentAsync(partials, 20m, -40, PaymentOutcome.REFUND_QUEUED));
        await PaymentAsync(partials, Expected, -30, PaymentOutcome.ACCEPTED);

        // İki tam ödeme; ikincisi bütünüyle iade edildi.
        var twice = await SeedPaidAsync();
        await PaymentAsync(twice, Expected, -30, PaymentOutcome.ACCEPTED);
        await RefundAsync(twice, BlockchainTransactionType.EXCESS_REFUND, Expected, -19,
            await PaymentAsync(twice, Expected, -20, PaymentOutcome.REFUND_QUEUED));

        // Eşik altı: eski kod alarm verdi, iade açmadı.
        var small = await SeedAwaitingPaymentAsync();
        await PaymentAsync(small, BelowThreshold, -5, PaymentOutcome.REFUND_BLOCKED);

        // Yanlış token iadesi ve henüz kesinleşmemiş ödeme.
        var wrongToken = await SeedAwaitingPaymentAsync();
        await RefundAsync(wrongToken, BlockchainTransactionType.WRONG_TOKEN_REFUND, 20m, -4,
            await PaymentAsync(wrongToken, 20m, -5, null, p =>
            {
                p.Type = BlockchainTransactionType.WRONG_TOKEN_INCOMING;
                p.ActualTokenAddress = KnownStablecoinContracts.Usdc;
            }));
        await PaymentAsync(wrongToken, Expected, -3, null, p =>
        {
            p.Status = BlockchainTransactionStatus.DETECTED;
            p.ConfirmedAt = null;
            p.ConfirmationCount = 0;
        });

        // İptal edilmiş, ödemesi iade edilmiş, sonra bir de geç ödeme gelmiş.
        var cancelled = await SeedPaidAsync(Cancelled(TransactionStatus.CANCELLED_ADMIN, -25));
        await RefundAsync(cancelled, BlockchainTransactionType.BUYER_REFUND, Expected, -24,
            await PaymentAsync(cancelled, Expected, -30, PaymentOutcome.ACCEPTED));
        await RefundAsync(cancelled, BlockchainTransactionType.LATE_PAYMENT_REFUND, Expected, -19,
            await PaymentAsync(cancelled, Expected, -20, PaymentOutcome.REFUND_QUEUED));

        // Tutulduğu için hiç işlenmemiş: hâlâ tutulan, fazlası yine de iade edilmiş, süresi dolup iptal olmuş.
        var held = await SeedAwaitingPaymentAsync();
        await HoldAsync(held.TransactionId);
        await PaymentAsync(held, Expected, 0, null, reported: true);
        var heldOver = await SeedAwaitingPaymentAsync();
        await HoldAsync(heldOver.TransactionId);
        await RefundAsync(heldOver, BlockchainTransactionType.EXCESS_REFUND, 9m, 0,
            await PaymentAsync(heldOver, 60m, 0, null, reported: true));
        var expired = await SeedAwaitingPaymentAsync(
            status: TransactionStatus.CANCELLED_TIMEOUT, customise: Cancelled(TransactionStatus.CANCELLED_TIMEOUT, -10));
        await PaymentAsync(expired, Expected, -30, null, reported: true);

        // Eşit iki fazladan ödeme, tek iade: hangisinin olduğu bilinemez.
        var ambiguous = await SeedPaidAsync();
        await PaymentAsync(ambiguous, Expected, -30, PaymentOutcome.ACCEPTED);
        await PaymentAsync(ambiguous, Expected, -20, PaymentOutcome.REFUND_BLOCKED);
        await PaymentAsync(ambiguous, Expected, -19, PaymentOutcome.REFUND_BLOCKED);
        await RefundAsync(ambiguous, BlockchainTransactionType.EXCESS_REFUND, Expected, -18, null);

        // Ödeme satırı olmayan iade.
        var orphan = await SeedPaidAsync(Cancelled(TransactionStatus.CANCELLED_ADMIN, -25));
        await RefundAsync(orphan, BlockchainTransactionType.BUYER_REFUND, Expected, -24, null);

        await using var ctx = CreateContext();
        var all = ctx.Database.GetMigrations().ToList();
        var index = all.FindIndex(m => m.EndsWith("_T176_PaymentOutcome", StringComparison.Ordinal));
        Assert.True(index > 0, "T176 migration not found in the assembly.");
        // Aşağı, yukarı ve bir kez daha: ikinci geçiş aynı sonucu yazar, raporu yinelemez.
        for (var round = 0; round < 2; round++)
        {
            await ctx.GetService<IMigrator>().MigrateAsync(all[index - 1]);
            await ctx.GetService<IMigrator>().MigrateAsync();
            await AssertBackfillAsync();
        }

        var before = await RefundIdsAsync();
        await ScanAsync();
        await ScanAsync();

        // Yalnız hiç işlenmemiş ödeme için iade açıldı: süresi dolmuş işlemin ödemesi.
        var opened = (await RefundIdsAsync()).Except(before).ToList();
        var late = Assert.Single(await RefundsAsync(expired.TransactionId));
        Assert.Equal([late.Id], opened);
        Assert.Equal((BlockchainTransactionType.LATE_PAYMENT_REFUND, 50.5m), (late.Type, late.Amount));

        // Tutma kalkınca kaybolmuş ödeme işlenir; iade edilmiş fazlalık yeniden iade edilmez.
        foreach (var deposit in new[] { held, heldOver })
        {
            await ReleaseAsync(deposit.TransactionId);
            Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, (await TransactionAsync(deposit.TransactionId)).Status);
        }
        Assert.Empty(await RefundsAsync(held.TransactionId));
        Assert.Single(await RefundsAsync(heldOver.TransactionId));

        // Süren işlemler iptal edilince yalnız kabul edilmiş ödeme döner.
        foreach (var deposit in new[] { exact, over, partials, twice, held, heldOver, small, wrongToken, ambiguous })
        {
            await CancelByAdminAsync(deposit.TransactionId);
            await DeliverRefundRequestsAsync(deposit.TransactionId);
        }
        await ScanAsync();

        Assert.Equal([50.5m], await RefundAmountsAsync(exact));
        Assert.Equal([8.5m, 50.5m], await RefundAmountsAsync(over));
        Assert.Equal([19.5m, 19.5m, 50.5m], await RefundAmountsAsync(partials));
        Assert.Equal([50.5m, 50.5m], await RefundAmountsAsync(twice));
        Assert.Equal([50.5m], await RefundAmountsAsync(held));
        Assert.Equal([8.5m, 50.5m], await RefundAmountsAsync(heldOver));
        Assert.Empty(await RefundAmountsAsync(small));
        Assert.Equal([19.5m], await RefundAmountsAsync(wrongToken));
        Assert.Equal([50.5m, 50.5m], await RefundAmountsAsync(cancelled));
        // Belirsiz işlemde kendiliğinden yeni iade açılmaz, yönetici uyarılır.
        Assert.Equal([50.5m], await RefundAmountsAsync(ambiguous));
        Assert.Equal(RefundBlockedReason.RefundSourceUnknown,
            Assert.Single(await EventsAsync<RefundBlockedAdminAlertEvent>(ambiguous.TransactionId)).Reason);
    }

    [Fact]
    public async Task A_Payment_Lost_In_A_Hold_Is_Refunded_When_The_Transaction_Is_Cancelled_After_The_Migration()
    {
        var held = await SeedAwaitingPaymentAsync();
        await HoldAsync(held.TransactionId);
        await PaymentAsync(held, Expected, 0, null, reported: true);
        var heldOver = await SeedAwaitingPaymentAsync();
        await HoldAsync(heldOver.TransactionId);
        await RefundAsync(heldOver, BlockchainTransactionType.EXCESS_REFUND, 9m, 0,
            await PaymentAsync(heldOver, 60m, 0, null, reported: true));
        await using (var ctx = CreateContext())
        {
            var all = ctx.Database.GetMigrations().ToList();
            var index = all.FindIndex(m => m.EndsWith("_T176_PaymentOutcome", StringComparison.Ordinal));
            await ctx.GetService<IMigrator>().MigrateAsync(all[index - 1]);
            await ctx.GetService<IMigrator>().MigrateAsync();
        }
        await AssertBackfillAsync();

        foreach (var deposit in new[] { held, heldOver })
        {
            await ReleaseAsync(deposit.TransactionId, EmergencyHoldReleaseAction.CANCEL);
            await DeliverRefundRequestsAsync(deposit.TransactionId);
        }

        Assert.Equal([50.5m], await RefundAmountsAsync(held));
        // Gelen 60'ın 9'u geçişten önce iade edilmişti: kalan 51 döner.
        Assert.Equal([8.5m, 50.5m], await RefundAmountsAsync(heldOver));
    }

    private async Task AssertBackfillAsync()
    {
        await using var ctx = CreateContext();
        var rows = await ctx.Set<BlockchainTransaction>().AsNoTracking().ToDictionaryAsync(b => b.Id);
        Assert.Equal(_outcomes.Count + _sources.Count, rows.Count);
        foreach (var (id, (outcome, why)) in _outcomes)
            Assert.True(outcome == rows[id].PaymentOutcome, $"{why}: beklenen {outcome}, yazılan {rows[id].PaymentOutcome}");
        foreach (var (id, (source, why)) in _sources)
            Assert.True(source == rows[id].RefundSourcePaymentId, $"{why}: iade kaynağı yanlış");

        var reports = await ctx.Set<AuditLog>().AsNoTracking()
            .Where(a => a.NewValue != null && a.NewValue.Contains(ReviewReason)).ToListAsync();
        Assert.All(reports, r => Assert.Equal(AuditAction.REFUND_BLOCKED, r.Action));
        Assert.Equal(
            _reported.Select(id => rows[id].TransactionId.ToString()).Distinct().Order(),
            reports.Select(r => r.EntityId).Order());
        Assert.All(_reported, id => Assert.Single(reports, r => r.NewValue!.Contains(id.ToString(), StringComparison.Ordinal)));
    }

    private Task<PaymentAddress> SeedPaidAsync(Action<Transaction>? customise = null)
    {
        return SeedAwaitingPaymentAsync(
            status: TransactionStatus.PAYMENT_RECEIVED,
            customise: t =>
            {
                t.PaymentReceivedAt = Start.UtcDateTime.AddMinutes(-30);
                customise?.Invoke(t);
            });
    }

    private static Action<Transaction> Cancelled(TransactionStatus status, int minutes) => t =>
    {
        t.Status = status;
        t.CancelledAt = Start.UtcDateTime.AddMinutes(minutes);
        t.CancelledBy = status == TransactionStatus.CANCELLED_ADMIN ? CancelledByType.ADMIN : CancelledByType.TIMEOUT;
        t.CancelReason = "T176 geçiş provası";
    };

    private async Task<Guid> PaymentAsync(
        PaymentAddress deposit, decimal amount, int minutes, PaymentOutcome? expected,
        Action<BlockchainTransaction>? customise = null, bool reported = false)
    {
        var at = Start.UtcDateTime.AddMinutes(minutes);
        var row = NewInbound(deposit.TransactionId, deposit.Id, deposit.Network, Hash(deposit.Network));
        row.ToAddress = deposit.Address;
        row.Amount = amount;
        row.Status = BlockchainTransactionStatus.CONFIRMED;
        row.ConfirmationCount = 20;
        row.BlockNumber = 100;
        row.ConfirmedAt = at;
        row.CreatedAt = at;
        customise?.Invoke(row);
        await using var ctx = CreateContext();
        ctx.Set<BlockchainTransaction>().Add(row);
        await ctx.SaveChangesAsync();
        _outcomes[row.Id] = (expected, $"{amount} ({minutes} dk)");
        if (reported) _reported.Add(row.Id);
        return row.Id;
    }

    /// <summary>Geçişten önceki kodun yazdığı iade; kaynağı boş. <paramref name="source"/> geçişin bulması gereken ödeme.</summary>
    private async Task RefundAsync(
        PaymentAddress deposit, BlockchainTransactionType type, decimal gross, int minutes, Guid? source)
    {
        var row = new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = deposit.TransactionId,
            Network = deposit.Network,
            Type = type,
            FromAddress = string.Empty,
            ToAddress = TronBuyer,
            Amount = gross - 0.5m,
            GasFee = 0.5m,
            Token = StablecoinType.USDT,
            ActualTokenAddress = type == BlockchainTransactionType.WRONG_TOKEN_REFUND ? KnownStablecoinContracts.Usdc : null,
            Status = BlockchainTransactionStatus.PENDING,
            CreatedAt = Start.UtcDateTime.AddMinutes(minutes),
        };
        await using var ctx = CreateContext();
        ctx.Set<BlockchainTransaction>().Add(row);
        await ctx.SaveChangesAsync();
        _sources[row.Id] = (source, $"{type} {gross}");
        if (source is null) _reported.Add(row.Id);
    }

    private async Task<List<Guid>> RefundIdsAsync()
    {
        await using var ctx = CreateContext();
        return await ctx.Set<BlockchainTransaction>().Where(b => b.PaymentAddressId == null).Select(b => b.Id).ToListAsync();
    }

    private async Task<List<decimal>> RefundAmountsAsync(PaymentAddress deposit) =>
        (await RefundsAsync(deposit.TransactionId)).Select(r => r.Amount).Order().ToList();
}
