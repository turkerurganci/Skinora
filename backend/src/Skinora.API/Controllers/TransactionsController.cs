using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skinora.API.RateLimiting;
using Skinora.Auth.Configuration;
using Skinora.Shared.Models;
using Skinora.Transactions.Application.Delivery;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.PayoutIssues;

namespace Skinora.API.Controllers;

/// <summary>
/// Transaction lifecycle endpoints — T83a list (07 §7.1), T45
/// (07 §7.2–§7.4), T46 (07 §7.5–§7.6), T123 confirm-ready (07 §7.6a), T126
/// confirm-receipt (07 §7.6b), T172g buyer-trade-url (07 §7.6c), T51 cancel
/// (07 §7.7), and T60 report-payout-issue (07 §7.11).
/// </summary>
[ApiController]
[Route("api/v1/transactions")]
public sealed class TransactionsController : ControllerBase
{
    private readonly ITransactionListService _list;
    private readonly ITransactionEligibilityService _eligibility;
    private readonly ITransactionParamsService _params;
    private readonly ITransactionCreationService _creation;
    private readonly ITransactionDetailService _detail;
    private readonly ITransactionAcceptanceService _acceptance;
    private readonly ITransactionReadinessService _readiness;
    private readonly IDeliveryConfirmationService _deliveryConfirmation;
    private readonly ITransactionCancellationService _cancellation;
    private readonly IPayoutIssueService _payoutIssues;
    private readonly IBuyerTradeUrlUpdateService _buyerTradeUrl;

    public TransactionsController(
        ITransactionListService list,
        ITransactionEligibilityService eligibility,
        ITransactionParamsService @params,
        ITransactionCreationService creation,
        ITransactionDetailService detail,
        ITransactionAcceptanceService acceptance,
        ITransactionReadinessService readiness,
        IDeliveryConfirmationService deliveryConfirmation,
        ITransactionCancellationService cancellation,
        IPayoutIssueService payoutIssues,
        IBuyerTradeUrlUpdateService buyerTradeUrl)
    {
        _list = list;
        _eligibility = eligibility;
        _params = @params;
        _creation = creation;
        _detail = detail;
        _acceptance = acceptance;
        _readiness = readiness;
        _deliveryConfirmation = deliveryConfirmation;
        _cancellation = cancellation;
        _payoutIssues = payoutIssues;
        _buyerTradeUrl = buyerTradeUrl;
    }

    /// <summary>T1 — <c>GET /transactions</c> (07 §7.1, T83a).</summary>
    /// <remarks>
    /// <para>
    /// Returns the caller's own transactions (seller or buyer) filtered by
    /// <c>tab</c>: <c>active</c>, <c>completed</c>, <c>cancelled</c>. The
    /// query parameter is optional; an unset or unrecognised value defaults
    /// to <c>active</c> per the 11 §T83a kabul kriteri.
    /// </para>
    /// <para>
    /// Pagination defaults: <c>page=1</c>, <c>pageSize=20</c> (clamped 1–100
    /// at the service). Order is <c>CreatedAt DESC</c>.
    /// </para>
    /// </remarks>
    [HttpGet("")]
    [Authorize(Policy = AuthPolicies.Authenticated)]
    [RateLimit("user-read")]
    public async Task<IActionResult> List(
        [FromQuery] string? tab,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();

        var resolvedTab = ParseTab(tab);
        var query = new TransactionListQuery(resolvedTab, page, pageSize);
        var result = await _list.ListAsync(userId, query, cancellationToken);
        return Ok(result);
    }

    private static TransactionListTab ParseTab(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return TransactionListTab.Active;
        return raw.Trim().ToLowerInvariant() switch
        {
            "active" => TransactionListTab.Active,
            "completed" => TransactionListTab.Completed,
            "cancelled" => TransactionListTab.Cancelled,
            _ => TransactionListTab.Active,
        };
    }

    /// <summary>T3 — <c>GET /transactions/eligibility</c> (07 §7.3).</summary>
    [HttpGet("eligibility")]
    [Authorize(Policy = AuthPolicies.Authenticated)]
    [RateLimit("user-read")]
    public async Task<ActionResult<EligibilityDto>> GetEligibility(CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();

        var dto = await _eligibility.GetAsync(userId, cancellationToken);
        return Ok(dto);
    }

    /// <summary>T4 — <c>GET /transactions/params</c> (07 §7.4).</summary>
    [HttpGet("params")]
    [Authorize(Policy = AuthPolicies.Authenticated)]
    [RateLimit("user-read")]
    public async Task<ActionResult<TransactionParamsDto>> GetParams(CancellationToken cancellationToken)
    {
        var dto = await _params.GetAsync(cancellationToken);
        return Ok(dto);
    }

    /// <summary>T2 — <c>POST /transactions</c> (07 §7.2).</summary>
    [HttpPost]
    [Authorize(Policy = AuthPolicies.Authenticated)]
    [RateLimit("user-write")]
    public async Task<IActionResult> Create(
        [FromBody] CreateTransactionRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        if (request is null)
            return BadRequest(ApiResponse<object>.Fail(
                TransactionErrorCodes.ValidationError,
                "Request body is required.",
                traceId: HttpContext.TraceIdentifier));

        var outcome = await _creation.CreateAsync(userId, request, cancellationToken);

        return outcome.Status switch
        {
            CreateTransactionStatus.Created => Created(
                $"/api/v1/transactions/{outcome.Body!.Id:D}",
                outcome.Body),

            CreateTransactionStatus.ValidationFailed => BadRequest(
                CreateErrorEnvelope(outcome)),

            CreateTransactionStatus.InvalidWallet => BadRequest(
                CreateErrorEnvelope(outcome)),

            CreateTransactionStatus.SanctionsMatch => StatusCode(
                StatusCodes.Status403Forbidden, CreateErrorEnvelope(outcome)),

            CreateTransactionStatus.SellerNotFound => Unauthorized(),

            CreateTransactionStatus.EligibilityFailed
                or CreateTransactionStatus.OpenLinkDisabled
                or CreateTransactionStatus.ItemNotInInventory
                or CreateTransactionStatus.ItemNotTradeable
                // T172g — 422 ITEM_NOT_TRACEABLE (owner decision S2).
                or CreateTransactionStatus.ItemNotTraceable
                or CreateTransactionStatus.PriceOutOfRange
                or CreateTransactionStatus.TimeoutOutOfRange
                or CreateTransactionStatus.BuyerSteamIdNotFound
                // T172i K1 — 422 SELF_TRADE_NOT_ALLOWED: a business-rule
                // rejection like its neighbours; the fix is another buyer.
                or CreateTransactionStatus.SelfTradeNotAllowed
                or CreateTransactionStatus.PayoutAddressCooldownActive
                or CreateTransactionStatus.SellerWalletAddressMissing
                // T121 — 422 INVENTORY_PRIVATE: same status and code the
                // inventory listing endpoint uses for the same condition
                // (07 §6.1), so the seller sees one vocabulary across the
                // create flow.
                or CreateTransactionStatus.InventoryPrivate
                // P2P-InventoryUnauthorizedMapping — 422 INVENTORY_NOT_FOUND:
                // the account has no CS2 inventory (Steam 401). Same code the
                // listing endpoint uses (07 §6.1); permanent, so not a 503.
                or CreateTransactionStatus.InventoryNotFound
                // T128 — 422 ITEM_ALREADY_LISTED (02 §2.3). 422 rather than
                // 409: every business-rule rejection this endpoint can produce
                // is a 422, and the seller's fix here is the same class of
                // action as its nearest neighbours (ITEM_NOT_TRADEABLE,
                // ITEM_NOT_IN_INVENTORY) — pick another item, or cancel the
                // open transaction.
                or CreateTransactionStatus.ItemAlreadyListed
                => UnprocessableEntity(CreateErrorEnvelope(outcome)),

            // 08 §2.2a — 403: Steam forbids this seller from trading, so the
            // listing can never be fulfilled. 403 rather than 422 because the
            // block is an account-level permission on Steam's side, matching
            // how the accept endpoint answers the same two conditions.
            CreateTransactionStatus.SteamAccountLimited
                or CreateTransactionStatus.SteamAccountTooNew
                => StatusCode(StatusCodes.Status403Forbidden, CreateErrorEnvelope(outcome)),

            // T121 — 503 STEAM_UNAVAILABLE: the inventory check is undecided,
            // not negative. Retryable, mirroring the accept endpoint's
            // fail-closed 503 (07 §7.6). T228 — INVENTORY_INCOMPLETE is the same
            // undecided check with its own reason.
            CreateTransactionStatus.SteamUnavailable
                or CreateTransactionStatus.InventoryIncomplete => StatusCode(
                StatusCodes.Status503ServiceUnavailable, CreateErrorEnvelope(outcome)),

            // T147 — 503 NETWORK_UNAVAILABLE (07 §1.3): an accepted network has
            // no configured service or is frozen. Retryable; details.network.
            CreateTransactionStatus.NetworkUnavailable => StatusCode(
                StatusCodes.Status503ServiceUnavailable, CreateErrorEnvelope(outcome)),

            // T169 — 422 NETWORK_MIN_AMOUNT_NOT_MET: the price is below an
            // accepted network's own minimum (TRON < 50 USDT).
            CreateTransactionStatus.NetworkMinAmountNotMet
                => UnprocessableEntity(CreateErrorEnvelope(outcome)),

            _ => StatusCode(StatusCodes.Status500InternalServerError),
        };
    }

    /// <summary>T5 — <c>GET /transactions/:id</c> (07 §7.5).</summary>
    /// <remarks>
    /// Public + authenticated; the service decides which surface to emit
    /// based on the JWT presence. Non-party authenticated callers get
    /// 403 <c>NOT_A_PARTY</c>; unauthenticated callers always get the
    /// trimmed public shape.
    /// </remarks>
    [HttpGet("{id:guid}")]
    [AllowAnonymous]
    [RateLimit("public")]
    public async Task<IActionResult> GetDetail(Guid id, CancellationToken cancellationToken)
    {
        Guid? callerId = TryGetUserId(out var userId) ? userId : null;
        var callerSteamId = User.FindFirstValue(AuthClaimTypes.SteamId);
        var outcome = await _detail.GetAsync(id, callerId, callerSteamId, cancellationToken);

        return outcome.Status switch
        {
            TransactionDetailStatus.Found => Ok(outcome.Body),

            TransactionDetailStatus.NotFound => NotFound(
                ApiResponse<object>.Fail(
                    outcome.ErrorCode!,
                    outcome.ErrorMessage!,
                    traceId: HttpContext.TraceIdentifier)),

            TransactionDetailStatus.NotAParty => StatusCode(
                StatusCodes.Status403Forbidden,
                ApiResponse<object>.Fail(
                    outcome.ErrorCode!,
                    outcome.ErrorMessage!,
                    traceId: HttpContext.TraceIdentifier)),

            _ => StatusCode(StatusCodes.Status500InternalServerError),
        };
    }

    /// <summary>T46 — <c>GET /transactions/by-invite/:token</c> (07 §7.5a).</summary>
    /// <remarks>
    /// Resolves the OPEN_LINK opaque invite token to the public-invite consume
    /// surface (04 §7.3 public variant). Public + authenticated; an
    /// authenticated token holder who is not yet a party is treated as a
    /// prospective buyer (<c>canAccept=true</c>). Accept stays id-based via
    /// <c>POST /transactions/:id/accept</c>. The literal <c>by-invite</c>
    /// segment never collides with the <c>{id:guid}</c> detail route.
    /// </remarks>
    [HttpGet("by-invite/{token}")]
    [AllowAnonymous]
    [RateLimit("public")]
    public async Task<IActionResult> GetByInvite(string token, CancellationToken cancellationToken)
    {
        Guid? callerId = TryGetUserId(out var userId) ? userId : null;
        var callerSteamId = User.FindFirstValue(AuthClaimTypes.SteamId);
        var outcome = await _detail.GetByInviteTokenAsync(token, callerId, callerSteamId, cancellationToken);

        return outcome.Status switch
        {
            TransactionDetailStatus.Found => Ok(outcome.Body),

            TransactionDetailStatus.NotFound => NotFound(
                ApiResponse<object>.Fail(
                    outcome.ErrorCode!,
                    outcome.ErrorMessage!,
                    traceId: HttpContext.TraceIdentifier)),

            TransactionDetailStatus.NotAParty => StatusCode(
                StatusCodes.Status403Forbidden,
                ApiResponse<object>.Fail(
                    outcome.ErrorCode!,
                    outcome.ErrorMessage!,
                    traceId: HttpContext.TraceIdentifier)),

            _ => StatusCode(StatusCodes.Status500InternalServerError),
        };
    }

    /// <summary>T6 — <c>POST /transactions/:id/accept</c> (07 §7.6).</summary>
    [HttpPost("{id:guid}/accept")]
    [Authorize(Policy = AuthPolicies.Authenticated)]
    [RateLimit("user-write")]
    public async Task<IActionResult> Accept(
        Guid id,
        [FromBody] AcceptTransactionRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        if (request is null)
            return BadRequest(ApiResponse<object>.Fail(
                TransactionErrorCodes.ValidationError,
                "Request body is required.",
                traceId: HttpContext.TraceIdentifier));

        var outcome = await _acceptance.AcceptAsync(userId, id, request, cancellationToken);

        return outcome.Status switch
        {
            AcceptTransactionStatus.Accepted => Ok(outcome.Body),

            AcceptTransactionStatus.NotFound => NotFound(
                AcceptErrorEnvelope(outcome)),

            AcceptTransactionStatus.NotAParty
                or AcceptTransactionStatus.SteamIdMismatch
                or AcceptTransactionStatus.SanctionsMatch
                or AcceptTransactionStatus.WalletCooldownActive
                or AcceptTransactionStatus.AccountFlagged
                // T119a — 403 MOBILE_AUTHENTICATOR_REQUIRED (07 §7.6).
                or AcceptTransactionStatus.MobileAuthenticatorRequired
                // 08 §2.2a — 403 STEAM_ACCOUNT_LIMITED / STEAM_ACCOUNT_TOO_NEW.
                // Separate codes from MOBILE_AUTHENTICATOR_REQUIRED because the
                // remedies differ (spend US$5 / wait N days / turn on MA) and
                // the escrow probe cannot distinguish them.
                or AcceptTransactionStatus.SteamAccountLimited
                or AcceptTransactionStatus.SteamAccountTooNew
                => StatusCode(StatusCodes.Status403Forbidden,
                    AcceptErrorEnvelope(outcome)),

            AcceptTransactionStatus.AlreadyAccepted
                or AcceptTransactionStatus.InvalidStateTransition
                => Conflict(AcceptErrorEnvelope(outcome)),

            AcceptTransactionStatus.ValidationFailed
                or AcceptTransactionStatus.InvalidWallet
                // T119a — 400 INVALID_TRADE_URL (07 §7.6). 400 (not the 422 the
                // U17 profile-save path returns) because 07 §7.6 pins it there.
                or AcceptTransactionStatus.InvalidTradeUrl
                => BadRequest(AcceptErrorEnvelope(outcome)),

            // T119a — 503 STEAM_UNAVAILABLE: Steam could not confirm the buyer's
            // Mobile Authenticator, so acceptance fails closed (08 §2.2) and the
            // caller may retry. Same code/status as 07 §7.6a confirm-ready.
            AcceptTransactionStatus.SteamUnavailable
                => StatusCode(StatusCodes.Status503ServiceUnavailable,
                    AcceptErrorEnvelope(outcome)),

            // T147 (07 §1.3) — 422 NETWORK_NOT_ACCEPTED: the chosen network is
            // not one of the listing's; 503 NETWORK_UNAVAILABLE: it has no
            // service or is frozen (fail closed, retryable). Both carry
            // details.network.
            AcceptTransactionStatus.NetworkNotAccepted
                or AcceptTransactionStatus.NetworkMinAmountNotMet
                => UnprocessableEntity(AcceptErrorEnvelope(outcome)),
            AcceptTransactionStatus.NetworkUnavailable
                => StatusCode(StatusCodes.Status503ServiceUnavailable,
                    AcceptErrorEnvelope(outcome)),

            AcceptTransactionStatus.BuyerNotFound => Unauthorized(),

            _ => StatusCode(StatusCodes.Status500InternalServerError),
        };
    }

    /// <summary>T6a — <c>POST /transactions/:id/confirm-ready</c> (07 §7.6a, T123).</summary>
    /// <remarks>
    /// No request body (07 §7.6a) — the seller is asserting a fact about state
    /// the platform verifies itself, so there is nothing for them to submit.
    /// </remarks>
    [HttpPost("{id:guid}/confirm-ready")]
    [Authorize(Policy = AuthPolicies.Authenticated)]
    [RateLimit("user-write")]
    public async Task<IActionResult> ConfirmReady(
        Guid id,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();

        var outcome = await _readiness.ConfirmReadyAsync(userId, id, cancellationToken);

        return outcome.Status switch
        {
            ConfirmReadyStatus.Confirmed => Ok(outcome.Body),

            ConfirmReadyStatus.NotFound => NotFound(ConfirmReadyErrorEnvelope(outcome)),

            ConfirmReadyStatus.NotAParty
                // 403 BUYER_MOBILE_AUTHENTICATOR_INACTIVE — its own code, not
                // MOBILE_AUTHENTICATOR_REQUIRED: the caller here is the seller
                // and the fix belongs to the buyer (07 §7.6a).
                or ConfirmReadyStatus.BuyerMobileAuthenticatorInactive
                // 08 §2.2a — same shape, two more conditions the seller is told
                // about but cannot fix: the buyer's account is limited, or it
                // is inside Steam's 15-day trade wait.
                or ConfirmReadyStatus.BuyerSteamAccountLimited
                or ConfirmReadyStatus.BuyerSteamAccountTooNew
                => StatusCode(StatusCodes.Status403Forbidden,
                    ConfirmReadyErrorEnvelope(outcome)),

            ConfirmReadyStatus.InvalidStateTransition
                or ConfirmReadyStatus.ItemNoLongerAvailable
                => Conflict(ConfirmReadyErrorEnvelope(outcome)),

            // 422 INVENTORY_PRIVATE — the seller's profile is hidden, so the
            // item could not be verified either way. Kept off the 409 above on
            // purpose: 409 would assert the item is gone. Same code and status
            // the create path uses for the same read (07 §7.2, T121).
            ConfirmReadyStatus.InventoryPrivate
                // P2P-InventoryUnauthorizedMapping — 422 INVENTORY_NOT_FOUND,
                // kept off the 409 for the same reason: nothing was found gone.
                or ConfirmReadyStatus.InventoryNotFound
                // T172g — 422 ITEM_NOT_TRACEABLE / BUYER_TRADE_URL_INVALID:
                // nothing was found gone; one is permanent for the item, the
                // other waits for the buyer's new trade link.
                or ConfirmReadyStatus.ItemNotTraceable
                or ConfirmReadyStatus.BuyerTradeUrlInvalid
                => UnprocessableEntity(ConfirmReadyErrorEnvelope(outcome)),

            // 503 STEAM_UNAVAILABLE — fail-closed and retryable (08 §2.2);
            // INVENTORY_INCOMPLETE (T228) is the same with the seller's reason.
            ConfirmReadyStatus.SteamUnavailable
                or ConfirmReadyStatus.InventoryIncomplete
                => StatusCode(StatusCodes.Status503ServiceUnavailable,
                    ConfirmReadyErrorEnvelope(outcome)),

            _ => StatusCode(StatusCodes.Status500InternalServerError),
        };
    }

    private ApiResponse<object> ConfirmReadyErrorEnvelope(ConfirmReadyOutcome outcome) =>
        ApiResponse<object>.Fail(
            outcome.ErrorCode ?? TransactionErrorCodes.ValidationError,
            outcome.ErrorMessage ?? "Readiness could not be confirmed.",
            traceId: HttpContext.TraceIdentifier);

    /// <summary>T6b — <c>POST /transactions/:id/confirm-receipt</c> (07 §7.6b, T126).</summary>
    /// <remarks>
    /// No request body (07 §7.6b) — the buyer is asserting one fact and the id is
    /// already in the route. Idempotent: a repeat on an already-delivered
    /// transaction returns 200 with the current state rather than a conflict.
    /// </remarks>
    [HttpPost("{id:guid}/confirm-receipt")]
    [Authorize(Policy = AuthPolicies.Authenticated)]
    [RateLimit("user-write")]
    public async Task<IActionResult> ConfirmReceipt(
        Guid id,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();

        var outcome = await _deliveryConfirmation.ConfirmReceiptAsync(userId, id, cancellationToken);

        return outcome.Status switch
        {
            // Both 200 by 07 §7.6b — the idempotent repeat is not an error, it
            // is the same answer a second time.
            ConfirmReceiptStatus.Confirmed
                or ConfirmReceiptStatus.AlreadyDelivered => Ok(outcome.Body),

            ConfirmReceiptStatus.NotFound => NotFound(ConfirmReceiptErrorEnvelope(outcome)),

            ConfirmReceiptStatus.NotAParty
                => StatusCode(StatusCodes.Status403Forbidden,
                    ConfirmReceiptErrorEnvelope(outcome)),

            ConfirmReceiptStatus.InvalidStateTransition
                => Conflict(ConfirmReceiptErrorEnvelope(outcome)),

            _ => StatusCode(StatusCodes.Status500InternalServerError),
        };
    }

    private ApiResponse<object> ConfirmReceiptErrorEnvelope(ConfirmReceiptOutcome outcome) =>
        ApiResponse<object>.Fail(
            outcome.ErrorCode ?? TransactionErrorCodes.ValidationError,
            outcome.ErrorMessage ?? "Receipt could not be confirmed.",
            traceId: HttpContext.TraceIdentifier);

    /// <summary>T6c — <c>PUT /transactions/:id/buyer-trade-url</c> (07 §7.6c, T172g).</summary>
    /// <remarks>
    /// The buyer replaces the trade link stored at acceptance after Steam
    /// rejected it. Validation mirrors 07 §7.6 md.2–md.3.
    /// </remarks>
    [HttpPut("{id:guid}/buyer-trade-url")]
    [Authorize(Policy = AuthPolicies.Authenticated)]
    [RateLimit("user-write")]
    public async Task<IActionResult> UpdateBuyerTradeUrl(
        Guid id,
        [FromBody] UpdateBuyerTradeUrlRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        if (request is null)
            return BadRequest(ApiResponse<object>.Fail(
                TransactionErrorCodes.ValidationError,
                "Request body is required.",
                traceId: HttpContext.TraceIdentifier));

        var outcome = await _buyerTradeUrl.UpdateAsync(userId, id, request, cancellationToken);

        return outcome.Status switch
        {
            UpdateBuyerTradeUrlStatus.Updated => Ok(outcome.Body),

            UpdateBuyerTradeUrlStatus.NotFound => NotFound(BuyerTradeUrlErrorEnvelope(outcome)),

            UpdateBuyerTradeUrlStatus.NotAParty
                or UpdateBuyerTradeUrlStatus.MobileAuthenticatorRequired
                => StatusCode(StatusCodes.Status403Forbidden,
                    BuyerTradeUrlErrorEnvelope(outcome)),

            UpdateBuyerTradeUrlStatus.InvalidStateTransition
                => Conflict(BuyerTradeUrlErrorEnvelope(outcome)),

            // 400 like 07 §7.6 for a malformed link; 422 for a well-formed link
            // that belongs to another Steam account.
            UpdateBuyerTradeUrlStatus.InvalidTradeUrlFormat
                => BadRequest(BuyerTradeUrlErrorEnvelope(outcome)),
            UpdateBuyerTradeUrlStatus.TradeUrlNotOwned
                => UnprocessableEntity(BuyerTradeUrlErrorEnvelope(outcome)),

            UpdateBuyerTradeUrlStatus.SteamUnavailable
                => StatusCode(StatusCodes.Status503ServiceUnavailable,
                    BuyerTradeUrlErrorEnvelope(outcome)),

            _ => StatusCode(StatusCodes.Status500InternalServerError),
        };
    }

    private ApiResponse<object> BuyerTradeUrlErrorEnvelope(UpdateBuyerTradeUrlOutcome outcome) =>
        ApiResponse<object>.Fail(
            outcome.ErrorCode ?? TransactionErrorCodes.ValidationError,
            outcome.ErrorMessage ?? "The trade link could not be saved.",
            traceId: HttpContext.TraceIdentifier);

    /// <summary>T7 — <c>POST /transactions/:id/cancel</c> (07 §7.7).</summary>
    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = AuthPolicies.Authenticated)]
    [RateLimit("user-write")]
    public async Task<IActionResult> Cancel(
        Guid id,
        [FromBody] CancelTransactionRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        if (request is null)
            return BadRequest(ApiResponse<object>.Fail(
                TransactionErrorCodes.ValidationError,
                "Request body is required.",
                traceId: HttpContext.TraceIdentifier));

        var outcome = await _cancellation.CancelAsync(userId, id, request, cancellationToken);

        return outcome.Status switch
        {
            CancelTransactionStatus.Cancelled => Ok(outcome.Body),

            CancelTransactionStatus.NotFound => NotFound(
                CancelErrorEnvelope(outcome)),

            CancelTransactionStatus.NotAParty => StatusCode(
                StatusCodes.Status403Forbidden,
                CancelErrorEnvelope(outcome)),

            CancelTransactionStatus.AccountSuspended => StatusCode(
                StatusCodes.Status403Forbidden,
                CancelErrorEnvelope(outcome)),

            CancelTransactionStatus.PaymentAlreadySent => UnprocessableEntity(
                CancelErrorEnvelope(outcome)),

            CancelTransactionStatus.InvalidStateTransition => Conflict(
                CancelErrorEnvelope(outcome)),

            CancelTransactionStatus.ValidationFailed => BadRequest(
                CancelErrorEnvelope(outcome)),

            _ => StatusCode(StatusCodes.Status500InternalServerError),
        };
    }

    private ApiResponse<object> CreateErrorEnvelope(CreateTransactionOutcome outcome) =>
        ApiResponse<object>.Fail(
            outcome.ErrorCode ?? TransactionErrorCodes.ValidationError,
            outcome.ErrorMessage ?? "Transaction could not be created.",
            details: outcome.ErrorDetails,
            traceId: HttpContext.TraceIdentifier);

    private ApiResponse<object> AcceptErrorEnvelope(AcceptTransactionOutcome outcome) =>
        ApiResponse<object>.Fail(
            outcome.ErrorCode ?? TransactionErrorCodes.ValidationError,
            outcome.ErrorMessage ?? "Transaction could not be accepted.",
            details: outcome.ErrorDetails,
            traceId: HttpContext.TraceIdentifier);

    private ApiResponse<object> CancelErrorEnvelope(CancelTransactionOutcome outcome) =>
        ApiResponse<object>.Fail(
            outcome.ErrorCode ?? TransactionErrorCodes.ValidationError,
            outcome.ErrorMessage ?? "Transaction could not be cancelled.",
            traceId: HttpContext.TraceIdentifier);

    /// <summary>T11 — <c>POST /transactions/:id/report-payout-issue</c> (07 §7.11).</summary>
    [HttpPost("{id:guid}/report-payout-issue")]
    [Authorize(Policy = AuthPolicies.Authenticated)]
    [RateLimit("user-write")]
    public async Task<IActionResult> ReportPayoutIssue(
        Guid id,
        [FromBody] ReportPayoutIssueRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        if (request is null)
            return BadRequest(ApiResponse<object>.Fail(
                PayoutIssueErrorCodes.ValidationError,
                "Request body is required.",
                traceId: HttpContext.TraceIdentifier));

        var outcome = await _payoutIssues.ReportAsync(userId, id, request, cancellationToken);

        return outcome.Status switch
        {
            ReportPayoutIssueStatus.Reported => Created(
                $"/api/v1/transactions/{id:D}/report-payout-issue/{outcome.Body!.IssueId:D}",
                outcome.Body),

            ReportPayoutIssueStatus.NotFound => NotFound(
                ReportPayoutIssueErrorEnvelope(outcome)),

            ReportPayoutIssueStatus.NotSeller => StatusCode(
                StatusCodes.Status403Forbidden,
                ReportPayoutIssueErrorEnvelope(outcome)),

            ReportPayoutIssueStatus.TransactionNotCompleted
                or ReportPayoutIssueStatus.IssueAlreadyReported
                => Conflict(ReportPayoutIssueErrorEnvelope(outcome)),

            ReportPayoutIssueStatus.ValidationFailed => BadRequest(
                ReportPayoutIssueErrorEnvelope(outcome)),

            _ => StatusCode(StatusCodes.Status500InternalServerError),
        };
    }

    private ApiResponse<object> ReportPayoutIssueErrorEnvelope(ReportPayoutIssueOutcome outcome) =>
        ApiResponse<object>.Fail(
            outcome.ErrorCode ?? PayoutIssueErrorCodes.ValidationError,
            outcome.ErrorMessage ?? "Payout issue could not be reported.",
            traceId: HttpContext.TraceIdentifier);

    private bool TryGetUserId(out Guid userId)
    {
        var claim = User.FindFirstValue(AuthClaimTypes.UserId);
        return Guid.TryParse(claim, out userId);
    }
}
