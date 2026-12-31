using Microsoft.EntityFrameworkCore;
using Skinora.Platform.Application.Wallets;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Services.WalletClosures;

/// <summary>
/// What an outbound row moves on chain, for the two money tools that have to
/// match a row with the chain: the closure (07 §9.32) and the retry (07 §9.37).
/// </summary>
internal static class OutboundRowTransferResolver
{
    /// <summary>Every row type that moves money out of an account of the platform.</summary>
    public static readonly BlockchainTransactionType[] OutboundTypes =
    [
        BlockchainTransactionType.SELLER_PAYOUT,
        BlockchainTransactionType.BUYER_REFUND,
        BlockchainTransactionType.EXCESS_REFUND,
        BlockchainTransactionType.WRONG_TOKEN_REFUND,
        BlockchainTransactionType.INCORRECT_AMOUNT_REFUND,
        BlockchainTransactionType.LATE_PAYMENT_REFUND,
        BlockchainTransactionType.SWEEP,
        BlockchainTransactionType.REFUND_FEE_SWEEP,
    ];

    /// <summary>
    /// The row's transfer, with the sender resolved the way the
    /// dispatcher would resolve it when the row does not record one (T172a — a
    /// row restored or re-created before it was ever sent): the payout's hot
    /// wallet; a refund's deposit (the transaction's payment address), or the
    /// hot wallet for a buyer refund after a confirmed sweep; a
    /// refund whose sweep is still in flight is unresolved (null: fail closed).
    /// </summary>
    public static async Task<TransferStatusExpectation?> ExpectationAsync(
        AppDbContext db,
        IStablecoinContractRegistry contracts,
        IPlatformWalletAddressProvider walletAddresses,
        BlockchainTransaction row,
        CancellationToken cancellationToken)
    {
        var direct = OutboundTransferExpectation.For(row, contracts, walletAddresses);
        if (direct is not null || !string.IsNullOrWhiteSpace(row.FromAddress)) return direct;

        var token = OutboundTransferExpectation.ChainToken(row, contracts);
        if (token is null || string.IsNullOrWhiteSpace(row.ToAddress)) return null;
        var contract = contracts.ResolveContractAddress(row.Network, token.Value);
        if (string.IsNullOrWhiteSpace(contract)) return null;

        var sender = await ResolveSenderAsync(db, walletAddresses, row, cancellationToken);
        return sender is null
            ? null
            : new TransferStatusExpectation(contract, sender, row.ToAddress, row.Amount);
    }

    /// <summary>
    /// T179 — every hot wallet the network is known to have had: today's, the
    /// ones payouts left and the ones sweeps went to.
    /// </summary>
    public static async Task<IReadOnlyList<string>> KnownHotWalletsAsync(
        AppDbContext db,
        IPlatformWalletAddressProvider walletAddresses,
        BlockchainNetwork network,
        CancellationToken cancellationToken)
    {
        var known = await db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(b => b.Network == network
                && ((b.Type == BlockchainTransactionType.SELLER_PAYOUT && b.FromAddress != "")
                    || b.Type == BlockchainTransactionType.SWEEP
                    || b.Type == BlockchainTransactionType.REFUND_FEE_SWEEP))
            .Select(b => b.Type == BlockchainTransactionType.SELLER_PAYOUT ? b.FromAddress : b.ToAddress)
            .Distinct()
            .ToListAsync(cancellationToken);
        var today = walletAddresses.For(network).HotWalletAddress;
        if (!string.IsNullOrWhiteSpace(today)) known.Add(today);
        return known.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static async Task<string?> ResolveSenderAsync(
        AppDbContext db,
        IPlatformWalletAddressProvider walletAddresses,
        BlockchainTransaction row,
        CancellationToken cancellationToken)
    {
        if (row.Type == BlockchainTransactionType.SELLER_PAYOUT)
        {
            var hot = walletAddresses.For(row.Network).HotWalletAddress;
            return string.IsNullOrWhiteSpace(hot) ? null : hot;
        }

        var source = RefundSource.Deposit;
        if (row.Type is not (BlockchainTransactionType.SWEEP or BlockchainTransactionType.REFUND_FEE_SWEEP))
        {
            source = await RefundSourceResolver.ResolveAsync(
                db, row.Network, row.Type, row.TransactionId, cancellationToken);
        }
        if (source == RefundSource.WaitForSweep) return null;
        if (source == RefundSource.HotWallet)
        {
            var hot = walletAddresses.For(row.Network).HotWalletAddress;
            return string.IsNullOrWhiteSpace(hot) ? null : hot;
        }

        return await DepositOfAsync(db, row, cancellationToken);
    }

    /// <summary>The deposit the transaction's payment arrived on — the dispatcher's rule.</summary>
    public static async Task<string?> DepositOfAsync(
        AppDbContext db, BlockchainTransaction row, CancellationToken cancellationToken)
    {
        var paymentAddressId = await db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(b => b.TransactionId == row.TransactionId
                && (b.Type == BlockchainTransactionType.BUYER_PAYMENT
                    || b.Type == BlockchainTransactionType.WRONG_TOKEN_INCOMING)
                && b.PaymentAddressId != null)
            .OrderBy(b => b.CreatedAt)
            .Select(b => b.PaymentAddressId)
            .FirstOrDefaultAsync(cancellationToken);
        if (paymentAddressId is null) return null;
        return await db.Set<PaymentAddress>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(p => p.Id == paymentAddressId.Value && p.Network == row.Network)
            .Select(p => p.Address)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
