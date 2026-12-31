using System.Globalization;
using Microsoft.EntityFrameworkCore.Metadata;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Webhooks;

/// <summary>A reported incoming transfer, as far as the ledger row takes it from the report.</summary>
/// <param name="TokenAddress">The contract that moved, for the log; stored only when <paramref name="StoresTokenAddress"/>.</param>
internal readonly record struct ReportedTransfer(
    string Amount,
    string TxHash,
    int EventIndex,
    string FromAddress,
    string ToAddress,
    string TokenAddress,
    bool StoresTokenAddress);

/// <summary>
/// ⚠ PARA (08 §3.4) — whether <c>BlockchainTransactions</c> can hold a reported
/// transfer. Most of its values come from the chain, so for a junk token from
/// whoever made it. A value the row cannot hold fails the save on every
/// attempt: answered with a 5xx, the chain service repeats it for good and
/// the payments behind it wait. Repeating cannot help, so the report is refused
/// before anything is written.
/// </summary>
/// <remarks>
/// The limits are read from the EF model, not repeated here: a column that
/// changes changes them too. An amount is never cut to fit. More decimals
/// than the column has are rounded by the driver as before (an 18-decimal token
/// is recorded at 6), so the size is checked on the rounded amount.
/// </remarks>
internal static class IncomingTransferLimits
{
    /// <summary>The amount to record, or the reason the transfer cannot be recorded.</summary>
    public static bool TryRead(IModel model, ReportedTransfer transfer, out decimal amount, out string reason)
    {
        var row = model.FindEntityType(typeof(BlockchainTransaction))!;

        // A number too large for decimal itself does not parse either.
        if (!decimal.TryParse(transfer.Amount, NumberStyles.Number, CultureInfo.InvariantCulture, out amount)
            || amount < 0m)
        {
            reason = "the amount is not a number this platform can read";
            return false;
        }

        var amountColumn = row.FindProperty(nameof(BlockchainTransaction.Amount))!;
        var scale = amountColumn.GetScale()!.Value;
        var firstTooLarge = (decimal)Math.Pow(10, amountColumn.GetPrecision()!.Value - scale);
        if (Math.Round(amount, scale, MidpointRounding.AwayFromZero) >= firstTooLarge)
        {
            reason = "the amount does not fit the column";
            return false;
        }

        if (transfer.EventIndex < 0)
        {
            reason = "the event index is negative";
            return false;
        }

        reason =
            TooLong(row, nameof(BlockchainTransaction.TxHash), transfer.TxHash)
            ?? TooLong(row, nameof(BlockchainTransaction.FromAddress), transfer.FromAddress)
            ?? TooLong(row, nameof(BlockchainTransaction.ToAddress), transfer.ToAddress)
            ?? (transfer.StoresTokenAddress
                ? TooLong(row, nameof(BlockchainTransaction.ActualTokenAddress), transfer.TokenAddress)
                : null)
            ?? string.Empty;
        return reason.Length == 0;
    }

    private static string? TooLong(IEntityType row, string column, string value) =>
        value.Length > row.FindProperty(column)!.GetMaxLength()
            ? $"{column} does not fit the column"
            : null;
}
