using System.IdentityModel.Tokens.Jwt;
using System.Linq.Expressions;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Medallion.Threading;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Skinora.Admin.Domain.Entities;
using Skinora.API.Outbox;
using Skinora.API.RateLimiting;
using Skinora.API.Startup;
using Skinora.API.Tests.Common;
using Skinora.Auth.Configuration;
using Skinora.Disputes.Domain.Entities;
using Skinora.Fraud.Domain.Entities;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration;

/// <summary>Integration tests for 07 §9.15–§9.18 (T39 — admin users + role assignment).</summary>
public class AdminUsersEndpointTests : IClassFixture<AdminUsersEndpointTests.Factory>
{
    private const string TestSecret = "admin-users-test-secret-key-minimum-32-chars!";
    private const string TestIssuer = "skinora";
    private const string TestAudience = "skinora-client";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly Factory _factory;

    public AdminUsersEndpointTests(Factory factory)
    {
        _factory = factory;
        _factory.Reset();
    }

    // ---------- AD15 GET /admin/users ----------

    [Fact]
    public async Task ListUsers_NoParams_ReturnsOnlyUsersWithRoles()
    {
        var caller = await _factory.CreateUserAsync(displayName: "Caller");
        var assigned = await _factory.CreateUserAsync(displayName: "AssignedAdmin");
        await _factory.CreateUserAsync(displayName: "RegularUser");

        var role = await _factory.CreateRoleAsync("Flag Yöneticisi");
        await _factory.AssignRoleAsync(assigned.Id, role.Id);

        var client = BuildClient(caller.Id, caller.SteamId, AuthRoles.SuperAdmin);
        var response = await client.GetAsync("/api/v1/admin/users");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var data = body.GetProperty("data");
        // T227 — the caller has a role too: without one the request is refused.
        Assert.Equal(2, data.GetProperty("totalCount").GetInt32());
        var items = data.GetProperty("items").EnumerateArray()
            .ToDictionary(i => i.GetProperty("displayName").GetString()!);
        Assert.Equal(["AssignedAdmin", "Caller"], items.Keys.Order());
        Assert.Equal(role.Id.ToString(),
            items["AssignedAdmin"].GetProperty("role").GetProperty("id").GetString());
    }

    [Fact]
    public async Task ListUsers_RoleIdFilter_RestrictsToRole()
    {
        var caller = await _factory.CreateUserAsync(displayName: "Caller");
        var u1 = await _factory.CreateUserAsync(displayName: "User1");
        var u2 = await _factory.CreateUserAsync(displayName: "User2");

        var role1 = await _factory.CreateRoleAsync("Rol 1");
        var role2 = await _factory.CreateRoleAsync("Rol 2");
        await _factory.AssignRoleAsync(u1.Id, role1.Id);
        await _factory.AssignRoleAsync(u2.Id, role2.Id);

        var client = BuildClient(caller.Id, caller.SteamId, AuthRoles.SuperAdmin);
        var response = await client.GetAsync($"/api/v1/admin/users?roleId={role1.Id}");

        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var items = body.GetProperty("data").GetProperty("items");
        Assert.Equal(1, items.GetArrayLength());
        Assert.Equal("User1", items[0].GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task ListUsers_SearchBroadensToNonAdmins()
    {
        var caller = await _factory.CreateUserAsync(displayName: "Caller");
        var nonAdmin = await _factory.CreateUserAsync(displayName: "Searchable");
        await _factory.CreateUserAsync(displayName: "Other");

        var client = BuildClient(caller.Id, caller.SteamId, AuthRoles.SuperAdmin);
        var response = await client.GetAsync("/api/v1/admin/users?search=Searchable");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var items = body.GetProperty("data").GetProperty("items");
        Assert.Equal(1, items.GetArrayLength());
        Assert.Equal(nonAdmin.Id.ToString(), items[0].GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, items[0].GetProperty("role").ValueKind);
    }

    [Fact]
    public async Task ListUsers_NonAdmin_Returns403()
    {
        var user = await _factory.CreateUserAsync();
        var client = BuildClient(user.Id, user.SteamId, AuthRoles.User);

        var response = await client.GetAsync("/api/v1/admin/users");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ---------- AD16 GET /admin/users/:steamId ----------

    [Fact]
    public async Task GetUserDetail_Active_ReturnsProfileAndStatus()
    {
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var target = await _factory.CreateUserAsync(displayName: "TargetUser", c =>
        {
            c.WalletAddresses.Add(UserWalletAddress.For(
                BlockchainNetwork.TRON, WalletAddressType.PAYOUT, "TXyzSeller", DateTime.UtcNow.AddDays(-3)));
            c.WalletAddresses.Add(UserWalletAddress.For(
                BlockchainNetwork.TRON, WalletAddressType.REFUND, "TAbcBuyer", DateTime.UtcNow.AddDays(-5)));
        });

        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);
        var response = await client.GetAsync($"/api/v1/admin/users/{target.SteamId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var data = body.GetProperty("data");

        var profile = data.GetProperty("profile");
        Assert.Equal("ACTIVE", profile.GetProperty("accountStatus").GetString());
        Assert.Equal("TargetUser", profile.GetProperty("displayName").GetString());

        var wallet = data.GetProperty("walletHistory");
        Assert.Equal(2, wallet.GetArrayLength());

        // T39 forward devir — empty placeholders for downstream wiring.
        Assert.Equal(0, data.GetProperty("flagHistory").GetArrayLength());
        Assert.Equal(0, data.GetProperty("disputeHistory").GetArrayLength());
        Assert.Equal(0, data.GetProperty("frequentCounterparties").GetArrayLength());
    }

    [Fact]
    public async Task GetUserDetail_Deactivated_ReturnsDeactivatedStatus()
    {
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var target = await _factory.CreateUserAsync(displayName: "Frozen", c =>
        {
            c.IsDeactivated = true;
            c.DeactivatedAt = DateTime.UtcNow.AddHours(-1);
        });

        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);
        var response = await client.GetAsync($"/api/v1/admin/users/{target.SteamId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("DEACTIVATED",
            body.GetProperty("data").GetProperty("profile")
                .GetProperty("accountStatus").GetString());
    }

    [Fact]
    public async Task GetUserDetail_UnknownSteamId_Returns404()
    {
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);

        var response = await client.GetAsync("/api/v1/admin/users/76561190000000000");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("USER_NOT_FOUND",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task GetUserDetail_WithActivity_AggregatesStatsAndBadgeSignals()
    {
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var target = await _factory.CreateUserAsync(displayName: "Active");
        var cp = await _factory.CreateUserAsync(displayName: "Counterparty");

        // 2 completed (volume = 2 × 102.00), 1 cancelled, 1 flagged (active),
        // 1 accepted (active), 1 on-hold (active). total = 6, terminal = 3.
        await _factory.CreateTransactionAsync(target.Id, cp.Id, TransactionStatus.COMPLETED);
        await _factory.CreateTransactionAsync(target.Id, cp.Id, TransactionStatus.COMPLETED);
        await _factory.CreateTransactionAsync(target.Id, cp.Id, TransactionStatus.CANCELLED_BUYER);
        await _factory.CreateTransactionAsync(target.Id, cp.Id, TransactionStatus.FLAGGED);
        await _factory.CreateTransactionAsync(target.Id, cp.Id, TransactionStatus.ACCEPTED);
        await _factory.CreateTransactionAsync(
            target.Id, cp.Id, TransactionStatus.PAYMENT_RECEIVED, isOnHold: true);

        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);
        var response = await client.GetAsync($"/api/v1/admin/users/{target.SteamId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
            .GetProperty("data");

        var stats = data.GetProperty("stats");
        Assert.Equal(6, stats.GetProperty("totalTransactions").GetInt32());
        Assert.Equal(2, stats.GetProperty("completedTransactions").GetInt32());
        Assert.Equal(1, stats.GetProperty("cancelledTransactions").GetInt32());
        Assert.Equal(1, stats.GetProperty("flaggedTransactions").GetInt32());
        Assert.Equal("204.00", stats.GetProperty("totalVolume").GetString());
        Assert.Equal(JsonValueKind.String, stats.GetProperty("lastTransactionAt").ValueKind);

        var profile = data.GetProperty("profile");
        Assert.Equal(3, profile.GetProperty("activeTransactionCount").GetInt32());
        Assert.True(profile.GetProperty("hasTransactionOnHold").GetBoolean());
    }

    // T118 regression — REFUNDED is terminal (05 §4.1) and the mirrored
    // terminal-state lists in AdminDashboardService / AdminTransactionQueryService
    // have always carried it, but AdminUserActivityProvider's copy did not. The
    // result was a refunded transaction still counted as "active" in S20 and
    // treated as holdable by the AD19d predicate.
    [Fact]
    public async Task GetUserDetail_RefundedTransaction_IsNotCountedAsActive()
    {
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var target = await _factory.CreateUserAsync(displayName: "Refunded");
        var cp = await _factory.CreateUserAsync(displayName: "Counterparty");

        await _factory.CreateTransactionAsync(target.Id, cp.Id, TransactionStatus.REFUNDED);
        await _factory.CreateTransactionAsync(target.Id, cp.Id, TransactionStatus.ACCEPTED);

        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);
        var response = await client.GetAsync($"/api/v1/admin/users/{target.SteamId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
            .GetProperty("data");

        Assert.Equal(2, data.GetProperty("stats").GetProperty("totalTransactions").GetInt32());
        // Only the ACCEPTED row is active.
        Assert.Equal(1, data.GetProperty("profile").GetProperty("activeTransactionCount").GetInt32());
    }

    [Fact]
    public async Task GetUserDetail_FlagHistory_IncludesAccountAndTransactionLevel()
    {
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var target = await _factory.CreateUserAsync(displayName: "Flagged");
        var seller = await _factory.CreateUserAsync(displayName: "Seller");

        var tx = await _factory.CreateTransactionAsync(
            seller.Id, target.Id, TransactionStatus.FLAGGED);

        await _factory.CreateFraudFlagAsync(target.Id, null,
            FraudFlagType.MULTI_ACCOUNT, FraudFlagScope.ACCOUNT_LEVEL, ReviewStatus.PENDING);
        await _factory.CreateFraudFlagAsync(target.Id, tx.Id,
            FraudFlagType.PRICE_DEVIATION, FraudFlagScope.TRANSACTION_PRE_CREATE, ReviewStatus.APPROVED);

        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);
        var response = await client.GetAsync($"/api/v1/admin/users/{target.SteamId}");

        var data = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
            .GetProperty("data");
        var flags = data.GetProperty("flagHistory");
        Assert.Equal(2, flags.GetArrayLength());

        var account = flags.EnumerateArray()
            .Single(f => f.GetProperty("type").GetString() == "MULTI_ACCOUNT");
        Assert.Equal(JsonValueKind.Null, account.GetProperty("transactionId").ValueKind);
        Assert.Equal("PENDING", account.GetProperty("reviewStatus").GetString());

        var txnFlag = flags.EnumerateArray()
            .Single(f => f.GetProperty("type").GetString() == "PRICE_DEVIATION");
        Assert.Equal(tx.Id.ToString(), txnFlag.GetProperty("transactionId").GetString());
        Assert.Equal("APPROVED", txnFlag.GetProperty("reviewStatus").GetString());
    }

    [Fact]
    public async Task GetUserDetail_DisputeHistory_IncludesSellerSideViaTransactionJoin()
    {
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var seller = await _factory.CreateUserAsync(displayName: "SellerParty");
        var buyer = await _factory.CreateUserAsync(displayName: "BuyerOpener");

        var tx = await _factory.CreateTransactionAsync(
            seller.Id, buyer.Id, TransactionStatus.COMPLETED);
        // Dispute opened by the buyer; the seller is equally a party and must
        // see it (proves the transaction-join, not an OpenedByUserId filter).
        await _factory.CreateDisputeAsync(
            tx.Id, buyer.Id, DisputeType.DELIVERY, DisputeStatus.CLOSED);

        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);
        var response = await client.GetAsync($"/api/v1/admin/users/{seller.SteamId}");

        var data = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
            .GetProperty("data");
        var disputes = data.GetProperty("disputeHistory");
        Assert.Equal(1, disputes.GetArrayLength());
        Assert.Equal(tx.Id.ToString(), disputes[0].GetProperty("transactionId").GetString());
        Assert.Equal("DELIVERY", disputes[0].GetProperty("type").GetString());
        Assert.Equal("CLOSED", disputes[0].GetProperty("status").GetString());
    }

    [Fact]
    public async Task GetUserDetail_FrequentCounterparties_RankedBySharedCount()
    {
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var target = await _factory.CreateUserAsync(displayName: "Trader");
        var freq = await _factory.CreateUserAsync(displayName: "FrequentPartner");
        var rare = await _factory.CreateUserAsync(displayName: "RarePartner");

        // target↔freq share 3 (2 as seller, 1 as buyer); target↔rare share 1.
        await _factory.CreateTransactionAsync(target.Id, freq.Id, TransactionStatus.COMPLETED);
        await _factory.CreateTransactionAsync(target.Id, freq.Id, TransactionStatus.COMPLETED);
        await _factory.CreateTransactionAsync(freq.Id, target.Id, TransactionStatus.COMPLETED);
        await _factory.CreateTransactionAsync(target.Id, rare.Id, TransactionStatus.COMPLETED);

        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);
        var response = await client.GetAsync($"/api/v1/admin/users/{target.SteamId}");

        var data = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
            .GetProperty("data");
        var cps = data.GetProperty("frequentCounterparties");
        Assert.Equal(2, cps.GetArrayLength());
        Assert.Equal(freq.SteamId, cps[0].GetProperty("steamId").GetString());
        Assert.Equal("FrequentPartner", cps[0].GetProperty("displayName").GetString());
        Assert.Equal(3, cps[0].GetProperty("transactionCount").GetInt32());
        Assert.Equal(rare.SteamId, cps[1].GetProperty("steamId").GetString());
        Assert.Equal(1, cps[1].GetProperty("transactionCount").GetInt32());
    }

    [Fact]
    public async Task GetUserDetail_AnonymizedCounterparty_ShownAsDeletedUser()
    {
        // B1 regression — a counterparty that deletes their account after the trade
        // is soft-deleted and hidden by the global User query filter, so the lookup
        // misses it. The §8.9.7 row must still resolve to the "Deleted User"
        // placeholder (empty SteamId → plain text, not a blank/broken link) the same
        // way the sibling AD7 UnknownParty() does (02 §19), so the wash-trading
        // counterparty that left the platform stays visible to the admin.
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var target = await _factory.CreateUserAsync(displayName: "Trader");
        var gone = await _factory.CreateUserAsync(displayName: "WillLeave");

        await _factory.CreateTransactionAsync(target.Id, gone.Id, TransactionStatus.COMPLETED);
        await _factory.AnonymizeUserAsync(gone.Id);

        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);
        var response = await client.GetAsync($"/api/v1/admin/users/{target.SteamId}");

        var data = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
            .GetProperty("data");
        var cps = data.GetProperty("frequentCounterparties");
        Assert.Equal(1, cps.GetArrayLength());
        Assert.Equal("Deleted User", cps[0].GetProperty("displayName").GetString());
        Assert.Equal(string.Empty, cps[0].GetProperty("steamId").GetString());
        Assert.Equal(1, cps[0].GetProperty("transactionCount").GetInt32());
    }

    [Fact]
    public async Task GetUserDetail_Reputation_ComputedFromDenormalizedCounters()
    {
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var target = await _factory.CreateUserAsync(displayName: "Reputable", c =>
        {
            c.CompletedTransactionCount = 5;              // > 3 default threshold
            c.SuccessfulTransactionRate = 0.80m;          // → ROUND(0.80 × 5, 1) = 4.0
        });
        // > 30-day default age threshold (re-stamped — see SetUserCreatedAtAsync).
        await _factory.SetUserCreatedAtAsync(target.Id, DateTime.UtcNow.AddDays(-60));

        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);
        var response = await client.GetAsync($"/api/v1/admin/users/{target.SteamId}");

        var data = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
            .GetProperty("data");
        Assert.Equal(4.0m,
            data.GetProperty("profile").GetProperty("reputationScore").GetDecimal());
    }

    [Fact]
    public async Task GetUserDetail_WalletHistory_IncludesCurrentAndPreviousAddresses()
    {
        // T105b — current addresses (current=true) come from the per-network
        // UserWalletAddress rows (T146), previous addresses (current=false)
        // from the append-only history. Every entry carries its network.
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var target = await _factory.CreateUserAsync(displayName: "Trader", c =>
        {
            c.WalletAddresses.Add(UserWalletAddress.For(
                BlockchainNetwork.TRON, WalletAddressType.PAYOUT, "TCurrentSeller", DateTime.UtcNow.AddDays(-1)));
            // Stored lowercase (06 §1.4), shown in its EIP-55 spelling.
            c.WalletAddresses.Add(UserWalletAddress.For(
                BlockchainNetwork.ETHEREUM, WalletAddressType.PAYOUT,
                "0x5aaeb6053f3e94c9b9a09f33669435e7ef1beaed", DateTime.UtcNow.AddDays(-2)));
        });
        await _factory.SeedWalletHistoryAsync(
            target.Id, "seller", "TOldSeller", DateTime.UtcNow.AddDays(-10));

        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);
        var response = await client.GetAsync($"/api/v1/admin/users/{target.SteamId}");

        var data = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
            .GetProperty("data");
        var wallet = data.GetProperty("walletHistory");
        Assert.Equal(3, wallet.GetArrayLength());

        // Current entries first — TRON, then Ethereum.
        Assert.Equal("TCurrentSeller", wallet[0].GetProperty("address").GetString());
        Assert.Equal("TRON", wallet[0].GetProperty("network").GetString());
        Assert.True(wallet[0].GetProperty("current").GetBoolean());
        Assert.Equal("0x5aAeb6053F3E94C9b9A09f33669435E7Ef1BeAed", wallet[1].GetProperty("address").GetString());
        Assert.Equal("ETHEREUM", wallet[1].GetProperty("network").GetString());
        Assert.True(wallet[1].GetProperty("current").GetBoolean());

        // Then the superseded address with its set date.
        Assert.Equal("seller", wallet[2].GetProperty("type").GetString());
        Assert.Equal("TOldSeller", wallet[2].GetProperty("address").GetString());
        Assert.Equal("TRON", wallet[2].GetProperty("network").GetString());
        Assert.False(wallet[2].GetProperty("current").GetBoolean());
        Assert.Equal(JsonValueKind.String, wallet[2].GetProperty("setAt").ValueKind);
    }

    [Fact]
    public async Task GetUserDetail_ReputationBreakdown_MirrorsDenormalizedCounters()
    {
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var target = await _factory.CreateUserAsync(displayName: "Reputable", c =>
        {
            c.CompletedTransactionCount = 8;
            c.SuccessfulTransactionRate = 0.75m;          // cancel = 1 - 0.75 = 0.25
        });

        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);
        var response = await client.GetAsync($"/api/v1/admin/users/{target.SteamId}");

        var profile = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
            .GetProperty("data").GetProperty("profile");
        Assert.Equal(8, profile.GetProperty("completedTransactionCount").GetInt32());
        Assert.Equal(0.75m, profile.GetProperty("successfulTransactionRate").GetDecimal());
        Assert.Equal(0.25m, profile.GetProperty("cancelRate").GetDecimal());
    }

    [Fact]
    public async Task GetUserDetail_ReputationBreakdown_NullRate_YieldsNullCancelRate()
    {
        // Mirrors UserProfileService.CancelRateFrom: cancel is null when rate is null.
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var target = await _factory.CreateUserAsync(displayName: "Fresh");

        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);
        var response = await client.GetAsync($"/api/v1/admin/users/{target.SteamId}");

        var profile = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
            .GetProperty("data").GetProperty("profile");
        Assert.Equal(0, profile.GetProperty("completedTransactionCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, profile.GetProperty("successfulTransactionRate").ValueKind);
        Assert.Equal(JsonValueKind.Null, profile.GetProperty("cancelRate").ValueKind);
    }

    // ---------- AD16b GET /admin/users/:steamId/transactions ----------

    [Fact]
    public async Task GetUserTransactions_Existing_ReturnsEmptyPagedResult()
    {
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var target = await _factory.CreateUserAsync(displayName: "Target");

        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);
        var response = await client.GetAsync(
            $"/api/v1/admin/users/{target.SteamId}/transactions");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var data = body.GetProperty("data");
        Assert.Equal(0, data.GetProperty("totalCount").GetInt32());
        Assert.Equal(0, data.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task GetUserTransactions_UnknownSteamId_Returns404()
    {
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);

        var response = await client.GetAsync(
            "/api/v1/admin/users/76561190000000999/transactions");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("USER_NOT_FOUND",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    // ---------- AD17 PUT /admin/users/:id/role ----------

    [Fact]
    public async Task AssignRole_NewAssignment_Returns200WithRoleAndAssignedAt()
    {
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var target = await _factory.CreateUserAsync(displayName: "Target");
        var role = await _factory.CreateRoleAsync("İşlem Denetçisi");

        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);
        var response = await client.PutAsJsonAsync(
            $"/api/v1/admin/users/{target.Id}/role", new { roleId = role.Id });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var data = body.GetProperty("data");
        Assert.Equal(target.Id.ToString(), data.GetProperty("userId").GetString());
        Assert.Equal(role.Id.ToString(),
            data.GetProperty("role").GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.String, data.GetProperty("assignedAt").ValueKind);

        var current = await _factory.GetActiveAssignmentRoleIdsAsync(target.Id);
        Assert.Single(current);
        Assert.Equal(role.Id, current[0]);
    }

    [Fact]
    public async Task AssignRole_ReplaceExistingRole_TombstonesPriorAssignment()
    {
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var target = await _factory.CreateUserAsync(displayName: "Target");
        var first = await _factory.CreateRoleAsync("İlk Rol");
        var second = await _factory.CreateRoleAsync("İkinci Rol");

        await _factory.AssignActiveRoleAsync(target.Id, first.Id);

        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);
        var response = await client.PutAsJsonAsync(
            $"/api/v1/admin/users/{target.Id}/role", new { roleId = second.Id });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var current = await _factory.GetActiveAssignmentRoleIdsAsync(target.Id);
        Assert.Single(current);
        Assert.Equal(second.Id, current[0]);

        var allIncludingTombstoned = await _factory.GetAllAssignmentRoleIdsAsync(target.Id);
        Assert.Equal(2, allIncludingTombstoned.Count);
    }

    [Fact]
    public async Task AssignRole_NullRoleId_ClearsAssignment()
    {
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var target = await _factory.CreateUserAsync(displayName: "Target");
        var role = await _factory.CreateRoleAsync("Var olan Rol");
        await _factory.AssignActiveRoleAsync(target.Id, role.Id);

        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);
        var response = await client.PutAsJsonAsync(
            $"/api/v1/admin/users/{target.Id}/role", new { roleId = (Guid?)null });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var data = body.GetProperty("data");
        Assert.Equal(JsonValueKind.Null, data.GetProperty("role").ValueKind);
        Assert.Equal(JsonValueKind.Null, data.GetProperty("assignedAt").ValueKind);

        var current = await _factory.GetActiveAssignmentRoleIdsAsync(target.Id);
        Assert.Empty(current);
    }

    [Fact]
    public async Task AssignRole_UnknownUser_Returns404UserNotFound()
    {
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var role = await _factory.CreateRoleAsync("Rol");

        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);
        var response = await client.PutAsJsonAsync(
            $"/api/v1/admin/users/{Guid.NewGuid()}/role", new { roleId = role.Id });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("USER_NOT_FOUND",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task AssignRole_UnknownRole_Returns404RoleNotFound()
    {
        var admin = await _factory.CreateUserAsync(displayName: "Admin");
        var target = await _factory.CreateUserAsync(displayName: "Target");

        var client = BuildClient(admin.Id, admin.SteamId, AuthRoles.SuperAdmin);
        var response = await client.PutAsJsonAsync(
            $"/api/v1/admin/users/{target.Id}/role", new { roleId = Guid.NewGuid() });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("ROLE_NOT_FOUND",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    // ---------- helpers ----------

    private HttpClient BuildClient(Guid userId, string steamId, string role)
    {
        AdminRows.Grant(_factory.Services, userId, role);
        var token = IssueAccessToken(userId, steamId, role);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static string IssueAccessToken(Guid userId, string steamId, string role)
    {
        var handler = new JwtSecurityTokenHandler();
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestSecret));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = TestIssuer,
            Audience = TestAudience,
            Subject = new ClaimsIdentity(new[]
            {
                new Claim(AuthClaimTypes.UserId, userId.ToString()),
                new Claim(AuthClaimTypes.SteamId, steamId),
                new Claim(AuthClaimTypes.Role, role),
            }),
            Expires = DateTime.UtcNow.AddMinutes(15),
            SigningCredentials = creds,
        };
        return handler.WriteToken(handler.CreateToken(descriptor));
    }

    private sealed class NoopBackgroundJobScheduler : IBackgroundJobScheduler
    {
        public string Schedule<T>(Expression<Action<T>> methodCall, TimeSpan delay)
            => Guid.NewGuid().ToString("N");
        public string Enqueue<T>(Expression<Action<T>> methodCall)
            => Guid.NewGuid().ToString("N");
        public bool Delete(string jobId) => true;
        public void AddOrUpdateRecurring<T>(
            string jobId, Expression<Action<T>> methodCall, string cronExpression)
        { }
    }

    public sealed class Factory : WebApplicationFactory<Program>
    {
        private readonly SqliteConnection _connection;
        private int _userSuffix;
        private int _roleSuffix;
        private const string SteamIdPrefix = "76561198777666";

        public Factory()
        {
            _connection = new SqliteConnection("DataSource=:memory:");
            _connection.Open();
        }

        public async Task<User> CreateUserAsync(
            string? displayName = null, Action<User>? customize = null)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var suffix = Interlocked.Increment(ref _userSuffix);
            var user = new User
            {
                Id = Guid.NewGuid(),
                // T166 — TosAcceptanceGateFilter rejects an account without both
                // stamps; endpoint tests act as an account that has accepted.
                TosAcceptedVersion = "1.0",
                TosAcceptedAt = DateTime.UtcNow,
                AgeConfirmedAt = DateTime.UtcNow,
                SteamId = $"{SteamIdPrefix}{suffix:D3}",
                SteamDisplayName = displayName ?? $"Tester{suffix:D3}",
                PreferredLanguage = "en",
                CreatedAt = DateTime.UtcNow.AddDays(-30),
            };
            customize?.Invoke(user);

            db.Set<User>().Add(user);
            await db.SaveChangesAsync();
            return user;
        }

        public async Task<AdminRole> CreateRoleAsync(string? name = null)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var suffix = Interlocked.Increment(ref _roleSuffix);
            var role = new AdminRole
            {
                Id = Guid.NewGuid(),
                Name = name ?? $"Role-{suffix}",
                Description = null,
                IsSuperAdmin = false,
            };
            db.Set<AdminRole>().Add(role);
            await db.SaveChangesAsync();
            return role;
        }

        public async Task AssignRoleAsync(Guid userId, Guid roleId)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Set<AdminUserRole>().Add(new AdminUserRole
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                AdminRoleId = roleId,
                AssignedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        public Task AssignActiveRoleAsync(Guid userId, Guid roleId)
            => AssignRoleAsync(userId, roleId);

        /// <summary>
        /// Re-stamp CreatedAt after creation. The audit pipeline overwrites
        /// CreatedAt to "now" on Add, so a back-dated account age (reputation
        /// threshold) only survives as a Modified update (same trick as the
        /// transaction helper's createdAtOverride).
        /// </summary>
        public async Task SetUserCreatedAtAsync(Guid userId, DateTime createdAt)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Set<User>().FirstAsync(u => u.Id == userId);
            user.CreatedAt = createdAt;
            await db.SaveChangesAsync();
        }

        /// <summary>
        /// Mirror <c>AccountLifecycleService.AnonymizeUserInPlace</c> (02 §19): flip
        /// the row to soft-deleted with the "Deleted User" placeholder + an ANON_
        /// SteamId, so a counterparty that left after the trade is hidden by the
        /// global <c>!IsDeleted</c> query filter exactly the way production hides it.
        /// </summary>
        public async Task AnonymizeUserAsync(Guid userId)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Set<User>().FirstAsync(u => u.Id == userId);
            user.SteamId = $"ANON_{Guid.NewGuid():N}"[..20];
            user.SteamDisplayName = "Deleted User";
            user.SteamAvatarUrl = null;
            user.IsDeleted = true;
            user.DeletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        // --- T105 activity seeding (mirrors AdminT63EndpointTests so the seeded
        // rows satisfy every Transaction CHECK constraint on SQL Server CI) ---

        public async Task<Transaction> CreateTransactionAsync(
            Guid sellerId,
            Guid? buyerId,
            TransactionStatus status,
            decimal price = 100m,
            DateTime? createdAtOverride = null,
            bool isOnHold = false)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            string? buyerSteamId = null;
            if (buyerId.HasValue)
            {
                buyerSteamId = await db.Set<User>()
                    .AsNoTracking()
                    .Where(u => u.Id == buyerId.Value)
                    .Select(u => u.SteamId)
                    .FirstAsync();
            }

            var nowUtc = DateTime.UtcNow;
            var tx = new Transaction
            {
                Id = Guid.NewGuid(),
                Status = status,
                SellerId = sellerId,
                BuyerId = buyerId,
                TargetBuyerSteamId = buyerSteamId,
                BuyerIdentificationMethod = buyerId.HasValue
                    ? BuyerIdentificationMethod.STEAM_ID
                    : BuyerIdentificationMethod.OPEN_LINK,
                BuyerRefundAddress = buyerId.HasValue ? "TXBuyerRefund000000" : null,
                InviteToken = buyerId.HasValue ? null : Guid.NewGuid().ToString("N")[..8],
                ItemAssetId = Guid.NewGuid().ToString("N")[..12],
                ItemClassId = "abc-class",
                ItemName = "AK-47 | Redline",
                ItemIconUrl = "https://steamcdn.example/img/test.png",
                StablecoinType = StablecoinType.USDT,
                Price = price,
                CommissionRate = 0.02m,
                CommissionAmount = price * 0.02m,
                TotalAmount = price * 1.02m,
                SellerPayoutAddress = "TXSellerPayout00000",
                PaymentTimeoutMinutes = 1440,
                IsOnHold = isOnHold,
                EmergencyHoldAt = isOnHold ? nowUtc : null,
                EmergencyHoldReason = isOnHold ? "Test hold" : null,
                EmergencyHoldByAdminId = isOnHold ? sellerId : null,
                TimeoutFrozenAt = isOnHold ? nowUtc : null,
                TimeoutFreezeReason = isOnHold ? TimeoutFreezeReason.EMERGENCY_HOLD : null,
                TimeoutRemainingSeconds = isOnHold ? 3600 : null,
                CompletedAt = status == TransactionStatus.COMPLETED
                    ? nowUtc.AddMinutes(-10)
                    : null,
                CancelledAt = status >= TransactionStatus.CANCELLED_TIMEOUT
                              && status != TransactionStatus.FLAGGED
                    ? nowUtc.AddMinutes(-5)
                    : null,
                CancelledBy = status switch
                {
                    TransactionStatus.CANCELLED_BUYER => CancelledByType.BUYER,
                    TransactionStatus.CANCELLED_SELLER => CancelledByType.SELLER,
                    TransactionStatus.CANCELLED_TIMEOUT => CancelledByType.TIMEOUT,
                    TransactionStatus.CANCELLED_ADMIN => CancelledByType.ADMIN,
                    // REFUNDED reuses the cancellation trail (05 §4.2) and
                    // CK_Transactions_Cancel rejects the row without it.
                    TransactionStatus.REFUNDED => CancelledByType.ADMIN,
                    _ => null,
                },
                CancelReason = status >= TransactionStatus.CANCELLED_TIMEOUT
                               && status != TransactionStatus.FLAGGED
                    ? "Fixture cancel reason"
                    : null,
            };

            db.Set<Transaction>().Add(tx);
            await db.SaveChangesAsync();

            if (createdAtOverride.HasValue)
            {
                tx.CreatedAt = createdAtOverride.Value;
                await db.SaveChangesAsync();
            }
            return tx;
        }

        public async Task SeedWalletHistoryAsync(
            Guid userId, string type, string address, DateTime? setAt)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Set<WalletAddressHistory>().Add(new WalletAddressHistory
            {
                UserId = userId,
                Type = type,
                Address = address,
                SetAt = setAt,
                CreatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        public async Task CreateFraudFlagAsync(
            Guid userId, Guid? transactionId, FraudFlagType type,
            FraudFlagScope flagScope, ReviewStatus status)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var reviewed = status != ReviewStatus.PENDING;
            db.Set<FraudFlag>().Add(new FraudFlag
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                TransactionId = transactionId,
                Scope = flagScope,
                Type = type,
                Details = "{}",
                Status = status,
                ReviewedAt = reviewed ? DateTime.UtcNow.AddMinutes(-1) : null,
                ReviewedByAdminId = reviewed ? userId : null,
            });
            await db.SaveChangesAsync();
        }

        public async Task CreateDisputeAsync(
            Guid transactionId, Guid openedByUserId, DisputeType type, DisputeStatus status)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Set<Dispute>().Add(new Dispute
            {
                Id = Guid.NewGuid(),
                TransactionId = transactionId,
                OpenedByUserId = openedByUserId,
                Type = type,
                Status = status,
                ResolvedAt = status == DisputeStatus.CLOSED
                    ? DateTime.UtcNow.AddMinutes(-1)
                    : null,
            });
            await db.SaveChangesAsync();
        }

        public async Task<List<Guid>> GetActiveAssignmentRoleIdsAsync(Guid userId)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return await db.Set<AdminUserRole>()
                .AsNoTracking()
                .Where(ur => ur.UserId == userId)
                .Select(ur => ur.AdminRoleId)
                .ToListAsync();
        }

        public async Task<List<Guid>> GetAllAssignmentRoleIdsAsync(Guid userId)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return await db.Set<AdminUserRole>()
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(ur => ur.UserId == userId)
                .Select(ur => ur.AdminRoleId)
                .ToListAsync();
        }

        public void Reset()
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            // T105b — WalletAddressHistory is append-only (IAppendOnly), so a
            // tracked RemoveRange would trip EnforceAppendOnly. Purge it with raw
            // SQL (bypasses the ChangeTracker guard); runs immediately, before the
            // User sweep below, so the FK chain (SQL Server CI) stays satisfied.
            db.Database.ExecuteSqlRaw("DELETE FROM WalletAddressHistory");

            // T105 — child activity rows reference users; delete them before the
            // User sweep below so the FK chain (SQL Server CI) doesn't trip.
            db.Set<Dispute>().RemoveRange(
                db.Set<Dispute>().IgnoreQueryFilters().ToList());
            db.Set<FraudFlag>().RemoveRange(
                db.Set<FraudFlag>().IgnoreQueryFilters().ToList());
            db.Set<Transaction>().RemoveRange(
                db.Set<Transaction>().IgnoreQueryFilters().ToList());

            db.Set<AdminUserRole>().RemoveRange(
                db.Set<AdminUserRole>().IgnoreQueryFilters().ToList());
            db.Set<AdminRolePermission>().RemoveRange(
                db.Set<AdminRolePermission>().IgnoreQueryFilters().ToList());
            db.Set<AdminRole>().RemoveRange(
                db.Set<AdminRole>().IgnoreQueryFilters().ToList());

            var seedIds = new[] { Skinora.Shared.Domain.Seed.SeedConstants.SystemUserId };
            // T146 — saved addresses reference Users (FK); remove them first.
            db.Set<UserWalletAddress>().RemoveRange(db.Set<UserWalletAddress>());
            db.Set<User>().RemoveRange(
                db.Set<User>().IgnoreQueryFilters().Where(u => !seedIds.Contains(u.Id)));
            db.SaveChanges();
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                "Server=(local);Database=SkinoraTest;Integrated Security=true;TrustServerCertificate=true");
            builder.UseSetting("Hangfire:DashboardEnabled", "false");

            builder.UseSetting("Jwt:Secret", TestSecret);
            builder.UseSetting("Jwt:Issuer", TestIssuer);
            builder.UseSetting("Jwt:Audience", TestAudience);
            builder.UseSetting("Jwt:AccessTokenExpiryMinutes", "15");
            builder.UseSetting("Jwt:RefreshTokenExpiryDays", "7");
            builder.UseSetting("Jwt:PreviousSecret", "");

            builder.UseSetting("SteamOpenId:Realm", "https://skinora.test");
            builder.UseSetting("SteamOpenId:ReturnToUrl",
                "https://skinora.test/api/v1/auth/steam/callback");
            builder.UseSetting("SteamOpenId:FrontendCallbackUrl",
                "https://localhost:3000/auth/callback");
            builder.UseSetting("SteamOpenId:DefaultReturnPath", "/dashboard");
            builder.UseSetting("SteamOpenId:WebApiKey", "");

            builder.ConfigureServices(services =>
            {
                var efDescriptors = services
                    .Where(d =>
                        d.ServiceType == typeof(DbContextOptions<AppDbContext>) ||
                        d.ServiceType == typeof(DbContextOptions) ||
                        d.ServiceType == typeof(AppDbContext) ||
                        (d.ServiceType.IsGenericType &&
                         d.ServiceType.Name.StartsWith("IDbContextOptionsConfiguration")) ||
                        (d.ServiceType.Namespace?.StartsWith("Microsoft.EntityFrameworkCore",
                            StringComparison.Ordinal) ?? false))
                    .ToList();
                foreach (var d in efDescriptors) services.Remove(d);

                services.AddDbContext<AppDbContext>(options => options.UseSqlite(_connection));

                var hangfireDescriptors = services
                    .Where(d =>
                        (d.ServiceType.Namespace?.StartsWith("Hangfire", StringComparison.Ordinal) ?? false) ||
                        (d.ImplementationType?.Namespace?.StartsWith("Hangfire", StringComparison.Ordinal) ?? false) ||
                        (d.ImplementationFactory?.Method.DeclaringType?.Assembly.GetName().Name?
                            .StartsWith("Hangfire", StringComparison.Ordinal) ?? false))
                    .ToList();
                foreach (var d in hangfireDescriptors) services.Remove(d);

                var startupHookDescriptors = services
                    .Where(d =>
                        d.ImplementationType == typeof(OutboxStartupHook) ||
                        d.ImplementationType == typeof(SettingsBootstrapHook))
                    .ToList();
                foreach (var d in startupHookDescriptors) services.Remove(d);

                services.RemoveAll<IBackgroundJobScheduler>();
                services.AddSingleton<IBackgroundJobScheduler, NoopBackgroundJobScheduler>();

                services.RemoveAll<IDistributedLockProvider>();
                services.AddSingleton<IDistributedLockProvider, InMemoryDistributedLockProvider>();

                var healthCheckDescriptors = services
                    .Where(d => d.ServiceType.FullName?.Contains("HealthCheck",
                        StringComparison.Ordinal) == true)
                    .ToList();
                foreach (var d in healthCheckDescriptors) services.Remove(d);
                services.AddHealthChecks();

                services.RemoveAll<IRateLimiterStore>();
                services.AddSingleton<IRateLimiterStore, InMemoryRateLimiterStore>();
            });
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            var host = base.CreateHost(builder);
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Database.EnsureCreated();
            return host;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) _connection.Dispose();
        }
    }
}
