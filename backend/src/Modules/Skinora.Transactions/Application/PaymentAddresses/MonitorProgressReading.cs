using System.Globalization;
using Skinora.Shared.Blockchain;

namespace Skinora.Transactions.Application.PaymentAddresses;

/// <summary>What the chain service says about one deposit (T198 — 08 §11.4).</summary>
public enum DepositMonitorState
{
    /// <summary>
    /// No usable answer: none came, it was not a 200, it was for another
    /// network, unreadable, stale, or the address was missing from it. The
    /// default, so a forgotten case waits.
    /// </summary>
    Unreadable = 0,

    /// <summary>Everything up to <see cref="DepositMonitorProgress.DeliveredThroughUtc"/> was read and accepted.</summary>
    Ok,

    /// <summary>The service is still reading the deposit's past (a restart).</summary>
    CatchingUp,

    /// <summary>The backend did not accept a report of the expected token.</summary>
    RefusedEvent,

    /// <summary>The service does not watch the address; the re-arm sweep adds it.</summary>
    NotWatched,
}

/// <summary>
/// Up to when every finalized transfer of the expected token to one deposit was
/// reported to the backend and accepted (T198 — 08 §11.4, ⚠ PARA). Only
/// <see cref="DepositMonitorState.Ok"/> carries a time; every other state means
/// "wait" and never "no payment came".
/// </summary>
public sealed record DepositMonitorProgress(
    DepositMonitorState State,
    DateTime? DeliveredThroughUtc,
    long? DeliveredThroughBlock)
{
    public static readonly DepositMonitorProgress Unreadable = new(DepositMonitorState.Unreadable, null, null);
}

/// <summary>The answers for the asked addresses; an address without one reads as "wait".</summary>
public sealed class MonitorProgressResult
{
    public static readonly MonitorProgressResult Unreadable =
        new(new Dictionary<string, DepositMonitorProgress>());

    private readonly IReadOnlyDictionary<string, DepositMonitorProgress> _byAddress;

    /// <param name="byAddress">Keyed by the canonical address.</param>
    internal MonitorProgressResult(IReadOnlyDictionary<string, DepositMonitorProgress> byAddress)
    {
        _byAddress = byAddress;
    }

    public DepositMonitorProgress For(string address) =>
        _byAddress.GetValueOrDefault(BlockchainAddress.Canonicalize(address), DepositMonitorProgress.Unreadable);
}

/// <summary>Body of <c>POST /api/monitor/progress</c>.</summary>
internal sealed record MonitorProgressRequestBody(string Network, IReadOnlyList<string> Addresses);

internal sealed record MonitorProgressResponse(
    string? Network,
    string? ReadAt,
    IReadOnlyList<MonitorProgressRow?>? Addresses);

internal sealed record MonitorProgressRow(
    string? Address,
    string? State,
    string? DeliveredThroughBlock,
    string? DeliveredThroughTime);

/// <summary>Turns one progress answer into states; anything doubtful is left out, which reads as "wait".</summary>
internal static class MonitorProgressReader
{
    /// <summary>The service refuses a longer list (08 §11.4).</summary>
    public const int MaxAddresses = 100;

    public static Dictionary<string, DepositMonitorProgress> Read(MonitorProgressResponse answer, DateTime nowUtc)
    {
        var result = new Dictionary<string, DepositMonitorProgress>();
        if (!ServiceAnswerTime.TryParse(answer.ReadAt, out var readAt)
            || !ServiceAnswerTime.IsFresh(readAt, nowUtc))
        {
            return result;
        }

        foreach (var row in answer.Addresses ?? [])
        {
            if (row?.Address is null) continue;
            // An address answered twice has no answer.
            if (!result.TryAdd(BlockchainAddress.Canonicalize(row.Address), ReadRow(row, readAt, nowUtc)))
                result[BlockchainAddress.Canonicalize(row.Address)] = DepositMonitorProgress.Unreadable;
        }

        return result;
    }

    private static DepositMonitorProgress ReadRow(MonitorProgressRow row, DateTime readAt, DateTime nowUtc)
    {
        switch (row.State)
        {
            case "OK":
                // A block time later than the read, or than our own clock, is a
                // wrong one: an order would be cancelled before its time is up.
                return ServiceAnswerTime.TryParse(row.DeliveredThroughTime, out var through)
                    && through <= readAt
                    && through <= nowUtc
                    && long.TryParse(row.DeliveredThroughBlock, NumberStyles.None, CultureInfo.InvariantCulture, out var block)
                    && block > 0
                        ? new DepositMonitorProgress(DepositMonitorState.Ok, through, block)
                        : DepositMonitorProgress.Unreadable;
            case "CATCHING_UP":
                return new DepositMonitorProgress(DepositMonitorState.CatchingUp, null, null);
            case "REFUSED_EVENT":
                return new DepositMonitorProgress(DepositMonitorState.RefusedEvent, null, null);
            case "NOT_WATCHED":
                return new DepositMonitorProgress(DepositMonitorState.NotWatched, null, null);
            default:
                return DepositMonitorProgress.Unreadable;
        }
    }
}

/// <summary>The <c>readAt</c> rule the two T198 answers share.</summary>
internal static class ServiceAnswerTime
{
    /// <summary>08 §11.5: an older answer is not used.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How far the service's clock may be ahead. Beyond it the age cannot be
    /// told: a clock running ahead would keep an old answer looking new.
    /// </summary>
    public static readonly TimeSpan MaxAhead = TimeSpan.FromSeconds(5);

    private static readonly string[] Formats =
        ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"];

    /// <summary>UTC only — a time without its zone would be off by hours without a sign.</summary>
    public static bool TryParse(string? value, out DateTime utc) =>
        DateTime.TryParseExact(
            value, Formats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out utc);

    public static bool IsFresh(DateTime readAtUtc, DateTime nowUtc) =>
        nowUtc - readAtUtc <= MaxAge && readAtUtc - nowUtc <= MaxAhead;
}
