using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.PaymentAddresses;
using Skinora.Transactions.Application.Steam;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Users.Application.Settings;
using Skinora.Users.Application.Wallet;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Transactions.Tests.Integration.Lifecycle;

/// <summary>
/// T184 criterion 10 — pins the ORDER of the accept and confirm-ready checks,
/// their error codes, messages and details, and every outside call each one
/// costs. Written and seen green on the code before the checks moved into the
/// shared condition classes, so the move is provably a move.
///
/// <para>
/// Each test starts with every condition broken at once and repairs them one by
/// one. The answer at every rung names the first condition still broken, so two
/// swapped checks change the answer at one rung at least.
/// </para>
/// </summary>
public class LifecycleConditionOrderTests : IntegrationTestBase
{
    static LifecycleConditionOrderTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        TransactionsModuleDbRegistration.RegisterTransactionsModule();
        Skinora.Platform.Infrastructure.Persistence.PlatformModuleDbRegistration.RegisterPlatformModule();
    }

    private const string SellerTronPayout = "TSUj7JoASMqs36TxFnpK9zsHs7wi1ji2vE";
    private const string BuyerTronRefund = "TMwDwmmHe5vTFDEiGNWF8RGxic9b8a2sdY";
    private const string SellerEthereumPayout = "0x5aaeb6053f3e94c9b9a09f33669435e7ef1beaed";
    private const string BuyerEthereumRefundLowercase = "0xfb6916095ca1df60bb79ce92ce3ea74c37c5d359";
    private const string SellerSteamId = "76561198000000310";
    private const string BuyerSteamId = "76561198000000311";
    private const string StrangerSteamId = "76561198000000312";
    private const string ItemAssetId = "27348562891";
    private const string ItemClassId = "310776959";
    private const string ItemInstanceId = "188530139";
    private const ulong SteamId64ToId32Offset = 76561197960265728UL;

    private readonly List<string> _calls = [];
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero));
    private RecordingOutbox _outbox = null!;
    private RecordingInventory _inventory = null!;
    private TradeHoldResult _hold = new(Available: false, Active: false, SetupGuideUrl: null);
    private SteamTradeEligibilityResult _eligibility = SteamTradeEligibilityResult.Limited;
    private bool _accountFlagged = true;
    private bool _networkOpen;
    private bool _sanctioned = true;
    private User _seller = null!;
    private User _buyer = null!;

    protected override async Task SeedAsync(AppDbContext context)
    {
        _seller = new User { Id = Guid.NewGuid(), SteamId = SellerSteamId, SteamDisplayName = "Seller" };
        _buyer = new User { Id = Guid.NewGuid(), SteamId = BuyerSteamId, SteamDisplayName = "Buyer" };
        context.Set<User>().AddRange(_seller, _buyer);
        await context.SaveChangesAsync();
        await context.ConfigureSettingAsync(TransactionAcceptanceService.RefundCooldownKey, "24");
        _outbox = new RecordingOutbox();
        _inventory = new RecordingInventory(_calls);
    }

    [Fact]
    public async Task Accept_Answers_Each_Broken_Condition_In_Todays_Order()
    {
        var listing = NewListing(BlockchainNetwork.ETHEREUM, price: 10m);
        listing.Status = TransactionStatus.FLAGGED;
        listing.AcceptDeadline = null;
        listing.SellerId = _buyer.Id;
        listing.TargetBuyerSteamId = StrangerSteamId;
        Context.Add(listing);
        var refundRow = UserWalletAddress.For(
            BlockchainNetwork.TRON, WalletAddressType.REFUND, BuyerTronRefund,
            _clock.GetUtcNow().UtcDateTime.AddHours(-1));
        refundRow.UserId = _buyer.Id;
        Context.Add(refundRow);
        await Context.SaveChangesAsync();
        await SetBuyerAsync(suspended: true);

        var id = Guid.NewGuid();
        var request = new AcceptTransactionRequest("", "not-a-url", Network: "SOLANA");
        Task<string> Rung() => AcceptAsync(id, request);

        Assert.Equal(
            "ValidationFailed|REFUND_ADDRESS_REQUIRED|refundWalletAddress is required (07 §7.6).|-|",
            await Rung());

        request = request with { RefundWalletAddress = "TNotAnAddress" };
        Assert.Equal(
            "ValidationFailed|VALIDATION_ERROR|network must be one of: TRON, ETHEREUM.|-|",
            await Rung());

        request = request with { Network = "TRON" };
        Assert.Equal("NotFound|TRANSACTION_NOT_FOUND|Transaction not found.|-|", await Rung());

        id = listing.Id;
        Assert.Equal("BuyerNotFound|ACCOUNT_FLAGGED|Buyer not found.|-|", await Rung());

        await SetBuyerAsync(suspended: false);
        Assert.Equal(
            "AccountFlagged|ACCOUNT_FLAGGED|Account is flagged and cannot accept transactions (02 §14.0).|-|flag",
            await Rung());

        _accountFlagged = false;
        Assert.Equal(
            "InvalidStateTransition|INVALID_STATE_TRANSITION|Cannot accept transaction in state FLAGGED (05 §4.2).|-|flag",
            await Rung());

        await SetListingAsync(id, s => s.SetProperty(t => t.Status, TransactionStatus.CREATED));
        Assert.Equal(
            "NotAParty|NOT_A_PARTY|Seller cannot accept their own listing (02 §6).|-|flag",
            await Rung());

        await SetListingAsync(id, s => s.SetProperty(t => t.SellerId, _seller.Id));
        Assert.Equal(
            "SteamIdMismatch|STEAM_ID_MISMATCH|Caller's Steam ID does not match the invited buyer.|-|flag",
            await Rung());

        await SetListingAsync(id, s => s.SetProperty(t => t.TargetBuyerSteamId, BuyerSteamId));
        Assert.Equal(
            "NetworkNotAccepted|NETWORK_NOT_ACCEPTED|The listing does not accept the TRON network."
            + "|{\"network\":\"TRON\"}|flag",
            await Rung());

        await AddOptionAsync(id, BlockchainNetwork.TRON, SellerTronPayout);
        Assert.Equal(
            "NetworkUnavailable|NETWORK_UNAVAILABLE|The TRON network is not open for new transactions."
            + "|{\"network\":\"TRON\"}|flag > network:TRON",
            await Rung());

        _networkOpen = true;
        Assert.Equal(
            // The column scale and the server culture decide how the number reads.
            $"NetworkMinAmountNotMet|NETWORK_MIN_AMOUNT_NOT_MET|Price {10.000000m} is below the TRON minimum {50m}."
            + "|{\"network\":\"TRON\",\"minAmount\":\"50.00\"}|flag > network:TRON",
            await Rung());

        await SetListingAsync(id, s => s.SetProperty(t => t.Price, 100m));
        Assert.Equal(
            "InvalidWallet|INVALID_WALLET_ADDRESS|refundWalletAddress fails TRON address validation (02 §12.3)."
            + "|{\"network\":\"TRON\",\"reason\":\"INVALID_FORMAT\",\"requiresConfirmation\":false}"
            + "|flag > network:TRON > address:TRON",
            await Rung());

        request = request with { RefundWalletAddress = BuyerTronRefund };
        Assert.Equal(
            "SanctionsMatch|SANCTIONS_MATCH|refundWalletAddress matched sanctions list 'TEST'.|-"
            + "|flag > network:TRON > address:TRON > sanctions:TRON",
            await Rung());

        _sanctioned = false;
        const string cheap = "flag > network:TRON > address:TRON > sanctions:TRON > trade-url";
        Assert.Equal(
            "InvalidTradeUrl|INVALID_TRADE_URL|steamTradeUrl is missing or not a valid Steam trade URL (07 §7.6).|-|" + cheap,
            await Rung());

        request = request with { SteamTradeUrl = TradeUrlOf(StrangerSteamId) };
        Assert.Equal(
            "InvalidTradeUrl|INVALID_TRADE_URL|steamTradeUrl does not belong to the accepting buyer's Steam account.|-|" + cheap,
            await Rung());

        request = request with { SteamTradeUrl = TradeUrlOf(BuyerSteamId) + "&utm=x" };
        Assert.Equal(
            "WalletCooldownActive|WALLET_CHANGE_COOLDOWN_ACTIVE|Refund-address cooldown is active (02 §12.3).|-|" + cheap,
            await Rung());

        _clock.Advance(TimeSpan.FromHours(24));
        const string withHold = cheap + " > hold:" + BuyerSteamId;
        Assert.Equal(
            "SteamUnavailable|STEAM_UNAVAILABLE|Steam could not be queried to verify the Mobile Authenticator (08 §2.2).|-|" + withHold,
            await Rung());

        _hold = new TradeHoldResult(true, false, null);
        Assert.Equal(
            "MobileAuthenticatorRequired|MOBILE_AUTHENTICATOR_REQUIRED|Buyer's Steam Mobile Authenticator is not active (02 §9.1).|-|" + withHold,
            await Rung());

        _hold = new TradeHoldResult(true, true, null);
        const string withEligibility = withHold + " > eligibility:" + BuyerSteamId;
        Assert.Equal(
            "SteamAccountLimited|STEAM_ACCOUNT_LIMITED|Buyer's Steam account is limited and cannot trade (08 §2.2a).|-|" + withEligibility,
            await Rung());

        _eligibility = SteamTradeEligibilityResult.TooNew(4);
        Assert.Equal(
            "SteamAccountTooNew|STEAM_ACCOUNT_TOO_NEW|Buyer's Steam account is inside Steam's 15-day trade wait (4 day(s) left).|-|" + withEligibility,
            await Rung());

        _eligibility = SteamTradeEligibilityResult.Unknown;
        Assert.Equal(
            "SteamUnavailable|STEAM_UNAVAILABLE|Steam could not be queried to verify trade eligibility (08 §2.2a).|-|" + withEligibility,
            await Rung());

        // Nothing was written on the way down.
        var untouched = await ReadListingAsync(id);
        Assert.Equal(TransactionStatus.CREATED, untouched.Status);
        Assert.Null(untouched.BuyerId);
        Assert.Null(untouched.Network);
        Assert.Null(untouched.BuyerTradeUrl);
        Assert.Empty(_outbox.Published);

        _eligibility = SteamTradeEligibilityResult.Eligible;
        Assert.Equal(
            "Accepted|-|-|-|" + withEligibility + " > fee:TRON > allocate",
            await Rung());

        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var accepted = await ReadListingAsync(id);
        Assert.Equal(TransactionStatus.ACCEPTED, accepted.Status);
        Assert.Equal(_buyer.Id, accepted.BuyerId);
        Assert.Equal(BlockchainNetwork.TRON, accepted.Network);
        Assert.Equal(SellerTronPayout, accepted.SellerPayoutAddress);
        Assert.Equal(BuyerTronRefund, accepted.BuyerRefundAddress);
        Assert.Equal(TradeUrlOf(BuyerSteamId), accepted.BuyerTradeUrl);
        Assert.Equal(1.5m, accepted.NetworkFeeAmount);
        Assert.Equal(103.5m, accepted.TotalAmount);
        Assert.Equal(nowUtc.AddMinutes(60), accepted.SellerConfirmDeadline);
        Assert.IsType<BuyerAcceptedEvent>(Assert.Single(_outbox.Published));

        Assert.Equal(
            "AlreadyAccepted|ALREADY_ACCEPTED|Transaction has already been accepted.|-|flag",
            await Rung());
    }

    [Fact]
    public async Task Accept_On_Ethereum_Asks_For_The_Lowercase_Confirmation_Before_Sanctions()
    {
        // The confirmation rung exists only on Ethereum, which has no minimum
        // price of its own: a 10 USDT listing goes straight to the address.
        var listing = NewListing(BlockchainNetwork.ETHEREUM, price: 10m);
        Context.Add(listing);
        await Context.SaveChangesAsync();
        _accountFlagged = false;
        _networkOpen = true;
        var request = new AcceptTransactionRequest(
            BuyerEthereumRefundLowercase, "not-a-url", Network: "ETHEREUM");

        Assert.Equal(
            "InvalidWallet|INVALID_WALLET_ADDRESS|The Ethereum refund address has no EIP-55 checksum (all lowercase or all uppercase); confirm it with confirmLowercase: true."
            + "|{\"network\":\"ETHEREUM\",\"reason\":\"CHECKSUM_CONFIRMATION_REQUIRED\",\"requiresConfirmation\":true}"
            + "|flag > network:ETHEREUM > address:ETHEREUM",
            await AcceptAsync(listing.Id, request));

        Assert.Equal(
            "SanctionsMatch|SANCTIONS_MATCH|refundWalletAddress matched sanctions list 'TEST'.|-"
            + "|flag > network:ETHEREUM > address:ETHEREUM > sanctions:ETHEREUM",
            await AcceptAsync(listing.Id, request with { ConfirmLowercase = true }));
    }

    [Fact]
    public async Task ConfirmReady_Answers_Each_Broken_Condition_In_Todays_Order()
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var transaction = NewListing(BlockchainNetwork.TRON, price: 100m);
        transaction.Network = BlockchainNetwork.TRON;
        transaction.BuyerId = _buyer.Id;
        transaction.BuyerRefundAddress = BuyerTronRefund;
        transaction.SellerPayoutAddress = SellerTronPayout;
        transaction.BuyerTradeUrl = "not-a-url";
        transaction.ItemTraceKey = null;
        transaction.IsOnHold = true;
        transaction.EmergencyHoldAt = nowUtc;
        transaction.EmergencyHoldReason = "test";
        transaction.EmergencyHoldByAdminId = _buyer.Id;
        transaction.TimeoutFrozenAt = nowUtc;
        transaction.TimeoutFreezeReason = TimeoutFreezeReason.EMERGENCY_HOLD;
        transaction.TimeoutRemainingSeconds = 600;
        Context.Add(transaction);
        await Context.SaveChangesAsync();
        await SetUserAsync(_seller.Id, deleted: true);
        await SetUserAsync(_buyer.Id, deleted: true);

        var caller = _buyer.Id;
        var id = Guid.NewGuid();
        Task<string> Rung() => ConfirmReadyAsync(caller, id);

        Assert.Equal("NotFound|TRANSACTION_NOT_FOUND|Transaction not found.|", await Rung());

        id = transaction.Id;
        Assert.Equal("NotAParty|NOT_A_PARTY|Only the seller can confirm readiness (07 §7.6a).|", await Rung());

        caller = _seller.Id;
        Assert.Equal(
            "InvalidStateTransition|INVALID_STATE_TRANSITION|Cannot confirm readiness in state CREATED (05 §4.2).|",
            await Rung());

        await SetListingAsync(id, s => s
            .SetProperty(t => t.Status, TransactionStatus.ACCEPTED)
            .SetProperty(t => t.AcceptedAt, nowUtc));
        Assert.Equal(
            "InvalidStateTransition|TRANSACTION_ON_HOLD|Transaction is under emergency hold (05 §4.5).|",
            await Rung());

        await SetListingAsync(id, s => s
            .SetProperty(t => t.IsOnHold, false)
            .SetProperty(t => t.TimeoutFrozenAt, (DateTime?)null)
            .SetProperty(t => t.TimeoutFreezeReason, (TimeoutFreezeReason?)null)
            .SetProperty(t => t.TimeoutRemainingSeconds, (int?)null));
        Assert.Equal(
            "SteamUnavailable|STEAM_UNAVAILABLE|The seller's Steam account could not be resolved.|",
            await Rung());

        await SetUserAsync(_seller.Id, deleted: false);
        const string item = "item:Fresh";
        _inventory.Item = InventoryLookupResult.NoInventory;
        Assert.Equal(
            "InventoryNotFound|INVENTORY_NOT_FOUND|The seller's Steam account has no CS2 inventory, so the item could not be verified (Steam 401).|" + item,
            await Rung());

        _inventory.Item = InventoryLookupResult.Private;
        Assert.Equal(
            "InventoryPrivate|INVENTORY_PRIVATE|The seller's Steam inventory is private, so the item could not be verified (08 §2.3).|" + item,
            await Rung());

        _inventory.Item = InventoryLookupResult.Unavailable;
        Assert.Equal(
            "SteamUnavailable|STEAM_UNAVAILABLE|The seller's Steam inventory could not be read (08 §2.3).|" + item,
            await Rung());

        _inventory.Item = InventoryLookupResult.NotFound;
        Assert.Equal(
            "ItemNoLongerAvailable|ITEM_NO_LONGER_AVAILABLE|The item is no longer in the seller's Steam inventory (07 §7.6a).|" + item,
            await Rung());

        _inventory.Item = InventoryLookupResult.Found(Item(tradeable: false, certificateOf: null));
        Assert.Equal(
            "ItemNoLongerAvailable|ITEM_NO_LONGER_AVAILABLE|The item is no longer tradeable (07 §7.6a).|" + item,
            await Rung());

        _inventory.Item = InventoryLookupResult.Found(Item(tradeable: true, certificateOf: null));
        Assert.Equal(
            "ItemNotTraceable|ITEM_NOT_TRACEABLE|This item cannot be tracked through Steam's trade protection (02 §9.2).|" + item,
            await Rung());

        await SetListingAsync(id, s => s.SetProperty(
            t => t.ItemTraceKey, FakeSteamInventoryReader.DefaultTraceKeyFor("11111111111")));
        Assert.Equal(
            "SteamUnavailable|STEAM_UNAVAILABLE|The item's certificate could not be read from Steam; try again shortly (08 §2.3).|" + item,
            await Rung());

        _inventory.Item = InventoryLookupResult.Found(Item(tradeable: true, certificateOf: ItemAssetId));
        Assert.Equal(
            "ItemNoLongerAvailable|ITEM_NO_LONGER_AVAILABLE|The item has changed since it was listed (07 §7.6a).|" + item,
            await Rung());

        await SetListingAsync(id, s => s.SetProperty(
            t => t.ItemTraceKey, FakeSteamInventoryReader.DefaultTraceKeyFor(ItemAssetId)));
        Assert.Equal(
            "SteamUnavailable|STEAM_UNAVAILABLE|The buyer's Steam account could not be resolved.|" + item,
            await Rung());

        await SetUserAsync(_buyer.Id, deleted: false);
        const string parsed = item + " > trade-url";
        Assert.Equal(
            "SteamUnavailable|STEAM_UNAVAILABLE|The buyer's stored trade URL could not be read (08 §2.2).|" + parsed,
            await Rung());

        await SetListingAsync(id, s => s.SetProperty(t => t.BuyerTradeUrl, TradeUrlOf(BuyerSteamId)));
        const string withHold = parsed + " > hold:" + BuyerSteamId;
        Assert.Equal(
            "SteamUnavailable|STEAM_UNAVAILABLE|Steam could not be queried to verify the buyer's Mobile Authenticator (08 §2.2).|" + withHold,
            await Rung());

        _hold = new TradeHoldResult(true, false, null);
        Assert.Equal(
            "BuyerMobileAuthenticatorInactive|BUYER_MOBILE_AUTHENTICATOR_INACTIVE|The buyer's Steam Mobile Authenticator is not active (02 §9.1).|" + withHold,
            await Rung());

        _hold = new TradeHoldResult(true, true, null);
        const string withEligibility = withHold + " > eligibility:" + BuyerSteamId;
        Assert.Equal(
            "BuyerSteamAccountLimited|BUYER_STEAM_ACCOUNT_LIMITED|The buyer's Steam account is limited and cannot trade (08 §2.2a).|" + withEligibility,
            await Rung());

        _eligibility = SteamTradeEligibilityResult.TooNew(4);
        Assert.Equal(
            "BuyerSteamAccountTooNew|BUYER_STEAM_ACCOUNT_TOO_NEW|The buyer's Steam account is inside Steam's 15-day trade wait (4 day(s) left).|" + withEligibility,
            await Rung());

        _eligibility = SteamTradeEligibilityResult.Unknown;
        Assert.Equal(
            "SteamUnavailable|STEAM_UNAVAILABLE|Steam could not be queried to verify the buyer's trade eligibility (08 §2.2a).|" + withEligibility,
            await Rung());

        _eligibility = SteamTradeEligibilityResult.Eligible;
        const string withPartner = withEligibility + " > partner-trace:" + BuyerSteamId;
        _inventory.Partner = PartnerTraceReadResult.Unreadable("STEAM_UNAVAILABLE");
        Assert.Equal(
            "SteamUnavailable|STEAM_UNAVAILABLE|The buyer's trade offer inventory could not be read (08 §2.4.1).|" + withPartner,
            await Rung());
        Assert.Empty(await Context.Set<PartnerInventoryObservation>().AsNoTracking().ToListAsync());
        Assert.Empty(_outbox.Published);

        _inventory.Partner = PartnerTraceReadResult.InvalidLink("TRADE_LINK_INVALID");
        Assert.Equal(
            "BuyerTradeUrlInvalid|BUYER_TRADE_URL_INVALID|Steam rejected the buyer's trade link; the buyer has been asked for the new one (07 §7.6c).|" + withPartner,
            await Rung());
        var stamped = await ReadListingAsync(id);
        Assert.Equal(TransactionStatus.ACCEPTED, stamped.Status);
        Assert.Equal(nowUtc, stamped.BuyerTradeUrlInvalidSince);
        Assert.IsType<BuyerTradeUrlInvalidEvent>(Assert.Single(_outbox.Published));
        _outbox.Published.Clear();

        _inventory.Partner = PartnerTraceReadResult.Read([], []);
        Assert.Equal("Confirmed|-|-|" + withPartner + " > class-baseline:Fresh", await Rung());

        var confirmed = await ReadListingAsync(id);
        Assert.Equal(TransactionStatus.SELLER_CONFIRMED, confirmed.Status);
        Assert.Equal(nowUtc, confirmed.SellerReadyConfirmedAt);
        Assert.Equal(nowUtc.AddMinutes(1440), confirmed.PaymentDeadline);
        Assert.Equal(nowUtc, confirmed.ItemTraceConfirmedAt);
        Assert.Equal(nowUtc, confirmed.BuyerTraceBaselineAt);
        Assert.Null(confirmed.BuyerTraceAlreadyHeldAt);
        Assert.Null(confirmed.BuyerTradeUrlInvalidSince);
        Assert.Equal(nowUtc, confirmed.BuyerBaselineCapturedAt);
        Assert.IsType<TransactionStatusChangedEvent>(Assert.Single(_outbox.Published));
        Assert.Equal(
            ["INVALID_LINK", "READ"],
            await Context.Set<PartnerInventoryObservation>().AsNoTracking()
                .OrderBy(o => o.Outcome).Select(o => o.Outcome).ToListAsync());
    }

    // ---------- running one rung ----------

    private async Task<string> AcceptAsync(Guid transactionId, AcceptTransactionRequest request)
    {
        _calls.Clear();
        await using var db = CreateContext();
        var outcome = await new TransactionAcceptanceService(
                db,
                new RecordingAddressValidator(_calls),
                new StubSanctions(_calls, () => _sanctioned),
                new StubFlags(_calls, () => _accountFlagged),
                new RecordingTradeUrlParser(_calls),
                new StubHold(_calls, () => _hold),
                new StubEligibility(_calls, () => _eligibility),
                _outbox,
                new StubNetworks(_calls, () => _networkOpen),
                new RecordingAllocator(_calls),
                new RecordingFeeQuotes(_calls),
                _clock)
            .AcceptAsync(_buyer.Id, transactionId, request, CancellationToken.None);
        Assert.Equal(outcome.Status == AcceptTransactionStatus.Accepted, outcome.Body is not null);
        return $"{outcome.Status}|{outcome.ErrorCode ?? "-"}|{outcome.ErrorMessage ?? "-"}|"
            + $"{(outcome.ErrorDetails is null ? "-" : JsonSerializer.Serialize(outcome.ErrorDetails))}|{Calls()}";
    }

    private async Task<string> ConfirmReadyAsync(Guid callerId, Guid transactionId)
    {
        _calls.Clear();
        await using var db = CreateContext();
        var outcome = await new TransactionReadinessService(
                db,
                _inventory,
                new RecordingTradeUrlParser(_calls),
                new StubHold(_calls, () => _hold),
                new StubEligibility(_calls, () => _eligibility),
                new TimeoutSchedulingService(db, new NoOpScheduler(), _clock),
                _outbox,
                StablecoinContractRegistry.FromOptions(new StablecoinContractOptions()),
                NullLogger<TransactionReadinessService>.Instance,
                _clock)
            .ConfirmReadyAsync(callerId, transactionId, CancellationToken.None);
        Assert.Equal(outcome.Status == ConfirmReadyStatus.Confirmed, outcome.Body is not null);
        return $"{outcome.Status}|{outcome.ErrorCode ?? "-"}|{outcome.ErrorMessage ?? "-"}|{Calls()}";
    }

    private string Calls() => string.Join(" > ", _calls);

    // ---------- the world ----------

    private Transaction NewListing(BlockchainNetwork network, decimal price)
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        return new Transaction
        {
            Id = Guid.NewGuid(),
            Status = TransactionStatus.CREATED,
            SellerId = _seller.Id,
            BuyerIdentificationMethod = BuyerIdentificationMethod.STEAM_ID,
            TargetBuyerSteamId = BuyerSteamId,
            ItemAssetId = ItemAssetId,
            ItemClassId = ItemClassId,
            ItemInstanceId = ItemInstanceId,
            ItemName = "AK-47 | Redline",
            StablecoinType = StablecoinType.USDT,
            Price = price,
            CommissionRate = 0.02m,
            CommissionAmount = 2m,
            TotalAmount = price + 2m,
            NetworkOptions =
            [
                new TransactionNetworkOption
                {
                    Id = Guid.NewGuid(),
                    Network = network,
                    SellerPayoutAddress = network == BlockchainNetwork.TRON ? SellerTronPayout : SellerEthereumPayout,
                    CreatedAt = nowUtc,
                },
            ],
            PaymentTimeoutMinutes = 1440,
            AcceptDeadline = nowUtc.AddDays(3),
        };
    }

    private static InventoryItemSnapshot Item(bool tradeable, string? certificateOf) =>
        new(ItemAssetId, ItemClassId, ItemInstanceId, "AK-47 | Redline",
            "AK-47 | Redline (Field-Tested)", null, "Field-Tested", "Rifle", null, tradeable)
        {
            AssetProperties = certificateOf is null
                ? []
                : [FakeSteamInventoryReader.CertificateProperty(
                    FakeSteamInventoryReader.DefaultCertificateFor(certificateOf))],
        };

    private static string TradeUrlOf(string steamId64) =>
        $"https://steamcommunity.com/tradeoffer/new/?partner={ulong.Parse(steamId64) - SteamId64ToId32Offset}&token=AbCdEfGh";

    private async Task<Transaction> ReadListingAsync(Guid id) =>
        await Context.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id);

    private Task SetListingAsync(
        Guid id,
        System.Linq.Expressions.Expression<Func<
            Microsoft.EntityFrameworkCore.Query.SetPropertyCalls<Transaction>,
            Microsoft.EntityFrameworkCore.Query.SetPropertyCalls<Transaction>>> set) =>
        Context.Set<Transaction>().Where(t => t.Id == id).ExecuteUpdateAsync(set);

    private Task AddOptionAsync(Guid id, BlockchainNetwork network, string payoutAddress)
    {
        Context.ChangeTracker.Clear();
        Context.Add(new TransactionNetworkOption
        {
            Id = Guid.NewGuid(),
            TransactionId = id,
            Network = network,
            SellerPayoutAddress = payoutAddress,
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
        });
        return Context.SaveChangesAsync();
    }

    private Task SetBuyerAsync(bool suspended) =>
        Context.Set<User>().Where(u => u.Id == _buyer.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsSuspended, suspended));

    private Task SetUserAsync(Guid userId, bool deleted) =>
        Context.Set<User>().IgnoreQueryFilters().Where(u => u.Id == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsDeleted, deleted));

    // ---------- recording fakes ----------

    private sealed class RecordingInventory(List<string> calls) : ISteamInventoryReader
    {
        public InventoryLookupResult Item { get; set; } = InventoryLookupResult.NotFound;
        public PartnerTraceReadResult Partner { get; set; } = PartnerTraceReadResult.Read([], []);

        public Task<InventoryLookupResult> GetItemAsync(
            string steamId64, string itemAssetId, InventoryReadFreshness freshness, CancellationToken cancellationToken)
        {
            Assert.Equal((SellerSteamId, ItemAssetId), (steamId64, itemAssetId));
            calls.Add($"item:{freshness}");
            return Task.FromResult(Item);
        }

        public Task<PartnerTraceReadResult> ReadPartnerTraceAsync(
            string steamId64, string tradeToken, string traceKey, CancellationToken cancellationToken)
        {
            Assert.Equal(("AbCdEfGh", FakeSteamInventoryReader.DefaultTraceKeyFor(ItemAssetId)), (tradeToken, traceKey));
            calls.Add($"partner-trace:{steamId64}");
            return Task.FromResult(Partner);
        }

        public Task<InventoryClassBaselineResult> CaptureClassBaselineAsync(
            string steamId64, string classId, string? instanceId,
            InventoryReadFreshness freshness, CancellationToken cancellationToken)
        {
            Assert.Equal((BuyerSteamId, ItemClassId, ItemInstanceId), (steamId64, classId, instanceId));
            calls.Add($"class-baseline:{freshness}");
            return Task.FromResult(InventoryClassBaselineResult.Captured([], []));
        }

        public Task<PartnerTraceReadResult> FindTraceInPublicInventoryAsync(
            string steamId64, string traceKey, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("not part of confirm-ready");

        public Task<InventoryFingerprintResult> CaptureInventoryFingerprintAsync(
            string steamId64, InventoryReadFreshness freshness, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("not part of confirm-ready");
    }

    private sealed class RecordingOutbox : IOutboxService
    {
        public List<IDomainEvent> Published { get; } = [];

        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            Published.Add(domainEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingAddressValidator(List<string> calls) : IWalletAddressValidator
    {
        private readonly WalletAddressValidator _real = new();

        public WalletAddressValidation Validate(BlockchainNetwork network, string? address)
        {
            calls.Add($"address:{network}");
            return _real.Validate(network, address);
        }
    }

    private sealed class RecordingTradeUrlParser(List<string> calls) : ITradeUrlParser
    {
        private readonly TradeUrlParser _real = new();

        public TradeUrlComponents? Parse(string? tradeUrl)
        {
            calls.Add("trade-url");
            return _real.Parse(tradeUrl);
        }
    }

    private sealed class StubSanctions(List<string> calls, Func<bool> match) : IWalletSanctionsCheck
    {
        public Task<WalletSanctionsDecision> EvaluateAsync(
            BlockchainNetwork network, string address, CancellationToken cancellationToken)
        {
            calls.Add($"sanctions:{network}");
            return Task.FromResult(match() ? WalletSanctionsDecision.Match("TEST") : WalletSanctionsDecision.NoMatch());
        }
    }

    private sealed class StubFlags(List<string> calls, Func<bool> flagged) : IAccountFlagChecker
    {
        public Task<bool> HasActiveAccountFlagAsync(Guid userId, CancellationToken cancellationToken)
        {
            calls.Add("flag");
            return Task.FromResult(flagged());
        }

        public Task<bool> HasPendingAccountFlagAsync(
            Guid userId, FraudFlagType type, CancellationToken cancellationToken) => Task.FromResult(false);
    }

    private sealed class StubHold(List<string> calls, Func<TradeHoldResult> result) : ITradeHoldChecker
    {
        public Task<TradeHoldResult> CheckAsync(
            string steamId64, string tradeOfferAccessToken, CancellationToken cancellationToken)
        {
            Assert.Equal("AbCdEfGh", tradeOfferAccessToken);
            calls.Add($"hold:{steamId64}");
            return Task.FromResult(result());
        }
    }

    private sealed class StubEligibility(List<string> calls, Func<SteamTradeEligibilityResult> result)
        : ISteamTradeEligibilityChecker
    {
        public Task<SteamTradeEligibilityResult> EvaluateAsync(User user, CancellationToken cancellationToken)
        {
            calls.Add($"eligibility:{user.SteamId}");
            return Task.FromResult(result());
        }
    }

    private sealed class StubNetworks(List<string> calls, Func<bool> open) : IBlockchainNetworkAvailability
    {
        public IReadOnlyList<BlockchainNetwork> OpenForNewTransactions() =>
            throw new InvalidOperationException("not part of acceptance");

        public bool IsOpenForNewTransactions(BlockchainNetwork network)
        {
            calls.Add($"network:{network}");
            return open();
        }
    }

    private sealed class RecordingFeeQuotes(List<string> calls) : INetworkFeeQuoteService
    {
        public Task<NetworkFeeQuote> GetBuyerNetworkFeeAsync(
            BlockchainNetwork network, StablecoinType token, CancellationToken cancellationToken)
        {
            calls.Add($"fee:{network}");
            return Task.FromResult(new NetworkFeeQuote(network, 1.5m, NetworkFeeSource.RuntimeEstimate));
        }
    }

    private sealed class RecordingAllocator(List<string> calls) : IPaymentAddressAllocator
    {
        public Task<PaymentAddressAllocationResult> AllocateAsync(
            Guid transactionId, CancellationToken cancellationToken)
        {
            calls.Add("allocate");
            return Task.FromResult(new PaymentAddressAllocationResult(
                PaymentAddressAllocationStatus.TransactionIneligible, transactionId, null, null, null));
        }
    }

    private sealed class NoOpScheduler : IBackgroundJobScheduler
    {
        public string Schedule<T>(System.Linq.Expressions.Expression<Action<T>> methodCall, TimeSpan delay) => "job";
        public string Enqueue<T>(System.Linq.Expressions.Expression<Action<T>> methodCall) => "job";
        public bool Delete(string jobId) => true;

        public void AddOrUpdateRecurring<T>(
            string jobId, System.Linq.Expressions.Expression<Action<T>> methodCall, string cronExpression)
        {
        }
    }
}
