using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Lifecycle;

/// <summary>
/// T172i K2 — builds the 07 §7.5 <c>paymentEvents</c> array from the ledger.
/// </summary>
/// <remarks>
/// <para>
/// Kaynak: <c>BlockchainTransactions</c>. Gelen satırlar <c>BUYER_PAYMENT</c>
/// ve <c>WRONG_TOKEN_INCOMING</c> (yalnız <c>CONFIRMED</c> — tutar doğrulaması
/// onayda koşar; <c>DETECTED</c> bir satır henüz yargılanmamıştır, onu
/// <c>payment</c> bloğu anlatır). Giden satırlar AmountValidationService'in
/// yazdığı dört iade türü: <c>INCORRECT_AMOUNT_REFUND</c>,
/// <c>EXCESS_REFUND</c>, <c>WRONG_TOKEN_REFUND</c>, <c>LATE_PAYMENT_REFUND</c>.
/// <c>BUYER_REFUND</c> (iptal iadesi) buraya girmez — o, <c>refund</c>
/// bloğunun konusudur ve reddedilmiş bir ödeme değildir.
/// </para>
/// <para>
/// İade satırı gelen satıra yabancı anahtarla bağlı değildir. İkisi aynı
/// birim işte yazılır (gelen satırın onayı + iade niyeti, tek
/// <c>SaveChanges</c>) ve iade satırı brüt tabanı taşır:
/// <c>Amount + GasFee</c> = iade edilen taban (T159a). Taban, gelen tutarın
/// kendisidir (eksik ödeme, yanlış token, gecikmeli ödeme, çoklu ödeme) ya da
/// fazla ödemede <c>gelen − beklenen</c>. Eşleme bu iki eşitliğe, uyumlu türe
/// ve zamana (iade satırı gelen satırın onayından önce yazılamaz) bakar;
/// eşleşmeyen iade satırı yine gösterilir (gelen tutarı bilinmeden) —
/// hiçbir iade ekrandan kaybolmaz.
/// </para>
/// <para>
/// İadesi olmayan gelen satır (iade eşiğin altında kaldı ve admin uyarısı
/// açıldı, ya da iade adresi yoktu) da bir olaydır: para platformda bekliyor
/// ve alıcı bunu bilmeli. Bu satırların türü gelen satırdan türetilir.
/// Kabul edilen ödeme (beklenen tutara eşit ya da üstünde, işlemi
/// PAYMENT_RECEIVED'a taşıyan ilk satır) olay değildir; fazla kısmı iade
/// edildiyse <c>EXCESS_AMOUNT</c> olarak görünür.
/// </para>
/// </remarks>
public static class PaymentEventProjector
{
    /// <summary>
    /// İade satırı gelen satırın onayıyla aynı birim işte yazılır; iki saat
    /// okuması arasındaki fark mikrosaniyedir. Bu pay yalnız saat farkını
    /// örter — bir iadeyi kendisinden sonra gelen bir ödemeye bağlamaz.
    /// </summary>
    private static readonly TimeSpan PairingClockSlack = TimeSpan.FromMinutes(1);

    private static readonly BlockchainTransactionType[] _incomingTypes =
    [
        BlockchainTransactionType.BUYER_PAYMENT,
        BlockchainTransactionType.WRONG_TOKEN_INCOMING,
    ];

    private static readonly BlockchainTransactionType[] _refundTypes =
    [
        BlockchainTransactionType.INCORRECT_AMOUNT_REFUND,
        BlockchainTransactionType.EXCESS_REFUND,
        BlockchainTransactionType.WRONG_TOKEN_REFUND,
        BlockchainTransactionType.LATE_PAYMENT_REFUND,
    ];

    public const string IncorrectAmount = "INCORRECT_AMOUNT";
    public const string ExcessAmount = "EXCESS_AMOUNT";
    public const string WrongToken = "WRONG_TOKEN";
    public const string LatePayment = "LATE_PAYMENT";

    /// <summary>The state facts the projection needs from the transaction row.</summary>
    public sealed record TransactionFacts(
        Guid Id,
        DateTime? PaymentReceivedAt,
        DateTime? CancelledAt);

    /// <summary>
    /// Loads the ledger rows for <paramref name="transactions"/> in two
    /// queries and returns each transaction's events, oldest first.
    /// </summary>
    /// <remarks>
    /// <paramref name="contracts"/> names a wrong-token event's token from its
    /// contract (T172i S1-1); without it such an event carries no symbol (the
    /// list reads only the event type).
    /// </remarks>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<PaymentEventDto>>> LoadAsync(
        AppDbContext db,
        IReadOnlyCollection<TransactionFacts> transactions,
        CancellationToken cancellationToken,
        IStablecoinContractRegistry? contracts = null)
    {
        var result = new Dictionary<Guid, IReadOnlyList<PaymentEventDto>>();
        if (transactions.Count == 0) return result;

        var ids = transactions.Select(t => t.Id).Distinct().ToList();

        var expectedById = await db.Set<PaymentAddress>()
            .AsNoTracking()
            .Where(p => ids.Contains(p.TransactionId))
            .Select(p => new { p.TransactionId, p.ExpectedAmount })
            .ToListAsync(cancellationToken);

        var rows = await db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .Where(b => ids.Contains(b.TransactionId)
                        && (_incomingTypes.Contains(b.Type) || _refundTypes.Contains(b.Type)))
            .Select(b => new LedgerRow(
                b.Id, b.TransactionId, b.Type, b.Status, b.TxHash, b.Amount, b.GasFee,
                b.CreatedAt, b.ConfirmedAt, b.Network, b.Token, b.ActualTokenAddress))
            .ToListAsync(cancellationToken);

        foreach (var facts in transactions)
        {
            var expected = expectedById
                .Where(e => e.TransactionId == facts.Id)
                .Select(e => (decimal?)e.ExpectedAmount)
                .FirstOrDefault();
            result[facts.Id] = Project(
                facts, expected, rows.Where(r => r.TransactionId == facts.Id).ToList(),
                contracts is null ? null : new ContractResolver(contracts.ResolveByContract));
        }

        return result;
    }

    /// <summary>One ledger row, as much of it as the projection reads.</summary>
    public sealed record LedgerRow(
        Guid Id,
        Guid TransactionId,
        BlockchainTransactionType Type,
        BlockchainTransactionStatus Status,
        string? TxHash,
        decimal Amount,
        decimal? GasFee,
        DateTime CreatedAt,
        DateTime? ConfirmedAt,
        BlockchainNetwork Network = BlockchainNetwork.TRON,
        StablecoinType Token = StablecoinType.USDT,
        string? ActualTokenAddress = null);

    /// <summary>
    /// Names the allowlisted token behind a contract on a network
    /// (<see cref="IStablecoinContractRegistry.ResolveByContract"/>); <c>null</c>
    /// for anything else.
    /// </summary>
    public delegate StablecoinType? ContractResolver(BlockchainNetwork network, string? contractAddress);

    /// <summary>
    /// Pure projection — exposed for unit tests. <paramref name="expected"/> is
    /// the deposit's <c>ExpectedAmount</c> (null when no deposit exists).
    /// </summary>
    public static IReadOnlyList<PaymentEventDto> Project(
        TransactionFacts facts,
        decimal? expected,
        IReadOnlyList<LedgerRow> rows,
        ContractResolver? resolveContract = null)
    {
        var incoming = rows
            .Where(r => _incomingTypes.Contains(r.Type) && r.Status == BlockchainTransactionStatus.CONFIRMED)
            .OrderBy(At)
            .ThenBy(r => r.Id)
            .ToList();
        var refunds = rows
            .Where(r => _refundTypes.Contains(r.Type))
            .OrderBy(r => r.CreatedAt)
            .ThenBy(r => r.Id)
            .ToList();

        // ---- The accepted payment: the first BUYER_PAYMENT at or above the
        // expected amount, on a transaction whose payment was received. ----
        LedgerRow? accepted = null;
        if (facts.PaymentReceivedAt.HasValue && expected.HasValue)
        {
            accepted = incoming.FirstOrDefault(i =>
                i.Type == BlockchainTransactionType.BUYER_PAYMENT
                && i.Amount >= expected.Value
                && At(i) <= facts.PaymentReceivedAt.Value + PairingClockSlack);
        }

        // ---- Pair each refund with the incoming row it answers. ----
        // The accepted payment can only own the refund of its EXCESS (gross =
        // received − expected); a whole-amount refund of the same size belongs
        // to a later duplicate transfer, never to the payment that was kept.
        var refundByIncoming = new Dictionary<Guid, LedgerRow>();
        var unpairedRefunds = new List<LedgerRow>();
        foreach (var refund in refunds)
        {
            var gross = refund.Amount + (refund.GasFee ?? 0m);
            var isExcess = refund.Type == BlockchainTransactionType.EXCESS_REFUND;
            var match = incoming.FirstOrDefault(i =>
                !refundByIncoming.ContainsKey(i.Id)
                && IsCompatible(i.Type, refund.Type)
                && At(i) <= refund.CreatedAt + PairingClockSlack
                && (accepted is not null && i.Id == accepted.Id
                    ? isExcess && i.Amount - expected!.Value == gross
                    : i.Amount == gross));
            if (match is null) unpairedRefunds.Add(refund);
            else refundByIncoming[match.Id] = refund;
        }

        var events = new List<(DateTime At, PaymentEventDto Event)>();
        foreach (var i in incoming)
        {
            refundByIncoming.TryGetValue(i.Id, out var refund);
            string? type;
            if (refund is not null)
            {
                type = TypeOfRefund(refund.Type);
            }
            else if (accepted is not null && i.Id == accepted.Id)
            {
                // Kabul edilen ödeme olay değildir; fazlası iade edilemediyse
                // (eşik altı / adres yok) yine de söylenir.
                type = expected.HasValue && i.Amount > expected.Value ? ExcessAmount : null;
            }
            else
            {
                type = ClassifyUnrefunded(i, facts, expected, accepted);
            }

            if (type is null) continue;
            events.Add((At(i), BuildEvent(type, i, refund, expected, resolveContract)));
        }

        foreach (var refund in unpairedRefunds)
            events.Add((refund.CreatedAt,
                BuildEvent(TypeOfRefund(refund.Type), incoming: null, refund, expected, resolveContract)));

        return events.OrderBy(e => e.At).Select(e => e.Event).ToList();
    }

    private static string? ClassifyUnrefunded(
        LedgerRow i, TransactionFacts facts, decimal? expected, LedgerRow? accepted)
    {
        if (i.Type == BlockchainTransactionType.WRONG_TOKEN_INCOMING) return WrongToken;
        if (facts.CancelledAt.HasValue && At(i) >= facts.CancelledAt.Value) return LatePayment;
        if (accepted is not null && At(i) >= At(accepted)) return ExcessAmount; // çoklu ödeme
        if (expected.HasValue && i.Amount < expected.Value) return IncorrectAmount;
        // Beklenen tutara eşit ama işlem ilerlemedi (ör. askıdayken geldi):
        // reddedilmiş bir ödeme değil, olay üretilmez.
        return null;
    }

    private static PaymentEventDto BuildEvent(
        string type, LedgerRow? incoming, LedgerRow? refund, decimal? expected,
        ContractResolver? resolveContract)
    {
        var (token, tokenContract) = TokenOf(incoming ?? refund!, resolveContract);
        return new(
            Type: type,
            ReceivedAmount: incoming is null ? null : MoneyFormat.Display(incoming.Amount),
            ExpectedAmount: expected.HasValue ? MoneyFormat.Display(expected.Value) : null,
            RefundTxHash: refund?.TxHash,
            OccurredAt: incoming is not null ? At(incoming) : refund!.CreatedAt,
            IncomingTxHash: incoming?.TxHash,
            RefundAmount: refund is null ? null : MoneyFormat.Display(refund.Amount),
            RefundFee: refund?.GasFee is { } fee ? MoneyFormat.Display(fee) : null,
            RefundStatus: refund is null ? null : RefundStatusOf(refund.Status),
            RefundedAt: refund?.Status == BlockchainTransactionStatus.CONFIRMED ? refund.ConfirmedAt : null,
            Token: token,
            TokenContract: tokenContract);
    }

    /// <summary>
    /// T172i (doğrulama tur 2 S4-3) — 07 §7.5 lists <c>refundStatus</c> as
    /// <c>PENDING</c> / <c>CONFIRMED</c> / <c>FAILED</c>. The ledger's
    /// <c>DETECTED</c> (the refund broadcast was seen on chain but has no
    /// confirmations yet — measured on a wrong-token refund in the UI tour) is
    /// not a fourth outcome for the user: the money has not arrived yet, so it
    /// is reported as <c>PENDING</c> instead of leaking the internal value.
    /// </summary>
    public static string RefundStatusOf(BlockchainTransactionStatus status) => status switch
    {
        BlockchainTransactionStatus.DETECTED => nameof(BlockchainTransactionStatus.PENDING),
        _ => status.ToString(),
    };

    /// <summary>
    /// T172i S1-1 — the token the event's money moved in. Validation round 1
    /// measured a wrong-token event drawn as "104.90 USDT received … 102.90
    /// USDT refunded": the screen used the transaction's token. A wrong-token
    /// row's <c>Token</c> column holds the EXPECTED stablecoin (06 §3.8) and its
    /// <c>ActualTokenAddress</c> the contract that actually landed — the refund
    /// is sent back in that same token — so the symbol comes from the contract
    /// allowlist, and stays null (with the contract) when it is not on it.
    /// Every other event moved the transaction's own token.
    /// </summary>
    private static (string? Token, string? TokenContract) TokenOf(
        LedgerRow source, ContractResolver? resolveContract)
    {
        if (source.Type is not (BlockchainTransactionType.WRONG_TOKEN_INCOMING
            or BlockchainTransactionType.WRONG_TOKEN_REFUND))
            return (source.Token.ToString(), null);

        var resolved = resolveContract?.Invoke(source.Network, source.ActualTokenAddress);
        return (resolved?.ToString(), source.ActualTokenAddress);
    }

    private static DateTime At(LedgerRow row) => row.ConfirmedAt ?? row.CreatedAt;

    private static bool IsCompatible(BlockchainTransactionType incoming, BlockchainTransactionType refund) =>
        refund == BlockchainTransactionType.WRONG_TOKEN_REFUND
            ? incoming == BlockchainTransactionType.WRONG_TOKEN_INCOMING
            : incoming == BlockchainTransactionType.BUYER_PAYMENT;

    private static string TypeOfRefund(BlockchainTransactionType refund) => refund switch
    {
        BlockchainTransactionType.INCORRECT_AMOUNT_REFUND => IncorrectAmount,
        BlockchainTransactionType.EXCESS_REFUND => ExcessAmount,
        BlockchainTransactionType.WRONG_TOKEN_REFUND => WrongToken,
        BlockchainTransactionType.LATE_PAYMENT_REFUND => LatePayment,
        _ => throw new ArgumentOutOfRangeException(nameof(refund), refund, "Not a rejected-payment refund type."),
    };
}
