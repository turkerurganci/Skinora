using System.Globalization;

namespace Skinora.Transactions.Application.PaymentAddresses;

/// <summary>
/// The hot wallet's 24-hour signing cap and what is left of it, as the signer
/// computes it at the last finalized block (T198 — 08 §11.5, ⚠ PARA). Reserves
/// nothing; the signer has the last word. There is no "unknown" value: an
/// answer that cannot be used is <c>null</c> at the port and means "no room".
/// </summary>
/// <param name="DailyCap">USDT.</param>
/// <param name="UsedOnChain">USDT.</param>
/// <param name="InFlight">Signed, not visible in the finalized block yet; USDT.</param>
/// <param name="Remaining">USDT, never negative.</param>
/// <param name="MaxSingleTransfer">The signer's cap on one transfer; USDT.</param>
/// <param name="ReadAtUtc">When the service began the read.</param>
public sealed record OutflowCapacity(
    decimal DailyCap,
    decimal UsedOnChain,
    decimal InFlight,
    decimal Remaining,
    decimal MaxSingleTransfer,
    DateTime ReadAtUtc)
{
    /// <summary>
    /// Whether it may still be used. Ask again at the moment of the decision:
    /// the answer was fresh when it was read, not when a lock was obtained.
    /// </summary>
    public bool IsFreshAt(DateTime nowUtc) => ServiceAnswerTime.IsFresh(ReadAtUtc, nowUtc);
}

internal sealed record OutflowCapacityResponse(
    string? Network,
    string? Token,
    int? WindowHours,
    string? DailyCap,
    string? UsedOnChain,
    string? InFlight,
    string? Remaining,
    string? MaxSingleTransfer,
    string? ReadAt);

internal static class OutflowCapacityReader
{
    /// <summary>Null = the answer cannot be used, i.e. no room.</summary>
    public static OutflowCapacity? Read(OutflowCapacityResponse answer, DateTime nowUtc)
    {
        if (answer.Token != "USDT"
            || answer.WindowHours != 24
            || !TryAmount(answer.DailyCap, out var cap)
            || !TryAmount(answer.UsedOnChain, out var used)
            || !TryAmount(answer.InFlight, out var inFlight)
            || !TryAmount(answer.Remaining, out var remaining)
            || !TryAmount(answer.MaxSingleTransfer, out var maxSingle)
            || !ServiceAnswerTime.TryParse(answer.ReadAt, out var readAt))
        {
            return null;
        }

        // The parts must give the remainder: a body that contradicts itself is a faulty one.
        if (!TryRemainder(cap, used, inFlight, out var expected) || remaining != expected) return null;

        var capacity = new OutflowCapacity(cap, used, inFlight, remaining, maxSingle, readAt);
        return capacity.IsFreshAt(nowUtc) ? capacity : null;
    }

    /// <summary>False when the parts are too large to add up: no room, not an exception.</summary>
    private static bool TryRemainder(decimal cap, decimal used, decimal inFlight, out decimal remainder)
    {
        try
        {
            remainder = Math.Max(0m, cap - used - inFlight);
            return true;
        }
        catch (OverflowException)
        {
            remainder = 0m;
            return false;
        }
    }

    /// <summary>Digits and a dot only: no sign, no exponent, no thousands separator.</summary>
    private static bool TryAmount(string? value, out decimal amount) =>
        decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);
}
