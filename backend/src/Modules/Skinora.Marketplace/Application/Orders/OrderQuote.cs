using Skinora.Transactions.Domain.Calculations;

namespace Skinora.Marketplace.Application.Orders;

/// <summary>
/// T193 (⚠ PARA) — what the buyer pays. The page (MK5), the comparison with the total the
/// buyer agreed to, the order row and the next offer all come from here, and the rounding
/// is P2P's (06 §8.3): the shown total and the written one cannot differ.
/// </summary>
public sealed record OrderQuote
{
    private OrderQuote()
    {
    }

    public decimal Price { get; private init; }
    public decimal CommissionRate { get; private init; }
    public decimal CommissionAmount { get; private init; }
    public decimal NetworkFeeAmount { get; private init; }
    public decimal TotalAmount { get; private init; }

    /// <exception cref="ArgumentException">A negative rate or fee, or an amount finer than a cent.</exception>
    public static OrderQuote Of(decimal price, decimal commissionRate, decimal networkFeeAmount)
    {
        var commission = FinancialCalculator.CalculateCommission(price, commissionRate);
        return new OrderQuote
        {
            Price = price,
            CommissionRate = commissionRate,
            CommissionAmount = commission,
            NetworkFeeAmount = networkFeeAmount,
            TotalAmount = FinancialCalculator.CalculateTotal(price, commission, networkFeeAmount),
        };
    }
}
