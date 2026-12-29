using System.Reflection;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.Steam;
using Skinora.Users.Application.Settings;
using Skinora.Users.Application.Wallet;

namespace Skinora.Transactions.Tests.Unit.Lifecycle;

/// <summary>
/// T184 criterion 11 — the buyer and handover conditions live in one place. The
/// P2P services keep nothing they could re-check a condition with, so a second
/// copy of the rule cannot be written there without this test noticing.
/// </summary>
public class SharedConditionsTests
{
    private static readonly Type[] ConditionPorts =
    [
        typeof(IWalletAddressValidator),
        typeof(IWalletSanctionsCheck),
        typeof(IAccountFlagChecker),
        typeof(ITradeUrlParser),
        typeof(ITradeHoldChecker),
        typeof(ISteamTradeEligibilityChecker),
        typeof(ISteamInventoryReader),
        typeof(IBlockchainNetworkAvailability),
    ];

    [Theory]
    [InlineData(typeof(TransactionAcceptanceService), typeof(BuyerConditions))]
    [InlineData(typeof(TransactionReadinessService), typeof(HandoverConditions))]
    public void Service_Holds_The_Shared_Conditions_And_No_Port_To_Repeat_Them(Type service, Type conditions)
    {
        var held = service
            .GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Select(f => f.FieldType)
            .ToList();

        Assert.Contains(conditions, held);
        Assert.Empty(held.Intersect(ConditionPorts));
    }
}
