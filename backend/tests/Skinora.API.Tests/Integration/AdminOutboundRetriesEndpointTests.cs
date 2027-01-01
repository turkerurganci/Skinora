using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using Skinora.API.Services.WalletClosures;
using Skinora.API.Tests.Common;
using Skinora.Auth.Configuration;
using Skinora.Shared.Enums;

namespace Skinora.API.Tests.Integration;

/// <summary>
/// T179 — HTTP boundary of the retry tool (AD66–AD70, 07 §9.37): who may call,
/// that the acting admin is the authenticated one, and how each refusal reads.
/// The rules are tested on the real schema in <c>OutboundRowRetryTests</c>.
/// </summary>
public class AdminOutboundRetriesEndpointTests : IClassFixture<AdminWalletsEndpointTests.Factory>
{
    private const string TestSecret = "admin-wallets-test-secret-key-minimum-32-chars!!";
    private const string Base = "/api/v1/admin/wallets/outbound-retries";
    private const string SomeId = "/11111111-1111-1111-1111-111111111111";

    private readonly AdminWalletsEndpointTests.Factory _factory;

    public AdminOutboundRetriesEndpointTests(AdminWalletsEndpointTests.Factory factory)
    {
        _factory = factory;
        _factory.Reset();
    }

    public static TheoryData<string, string> Endpoints() => new()
    {
        { "GET", Base },
        { "GET", Base + "/candidates" },
        { "POST", Base },
        { "POST", Base + SomeId + "/approve" },
        { "POST", Base + SomeId + "/reject" },
    };

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task Only_An_Admin_With_Manage_Settings_Reaches_The_Tool(string method, string url)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(_factory.CreateClient(), method, url)).StatusCode);

        var admin = await _factory.CreateUserAsync();
        var client = BuildClient(admin.Id, admin.SteamId, ["VIEW_FLAGS", "VIEW_TRANSACTIONS", "MANAGE_SANCTIONS"]);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(client, method, url)).StatusCode);
        Assert.Empty(_factory.RetryFake.Calls);
    }

    [Fact]
    public async Task Every_Step_Acts_As_The_Authenticated_Admin_Not_As_Anyone_The_Body_Names()
    {
        var admin = await _factory.CreateUserAsync();
        var other = await _factory.CreateUserAsync();
        var client = BuildClient(admin.Id, admin.SteamId, ["MANAGE_SETTINGS"]);
        var (rowId, retryId) = (Guid.NewGuid(), Guid.NewGuid());

        await client.PostAsJsonAsync(Base, new
        {
            blockchainTransactionId = rowId,
            reason = "because",
            proposedByAdminId = other.Id,
            adminId = other.Id,
        });
        await client.PostAsJsonAsync($"{Base}/{retryId}/approve", new { adminId = other.Id });
        await client.PostAsJsonAsync($"{Base}/{retryId}/reject", new { note = "no", adminId = other.Id });

        Assert.Equal(["propose", "approve", "reject"], _factory.RetryFake.Calls.Select(c => c.Call));
        Assert.All(_factory.RetryFake.Calls, c => Assert.Equal(admin.Id, c.Admin));
        Assert.Equal([rowId, "because"], _factory.RetryFake.Calls[0].Args);
        Assert.Equal([retryId], _factory.RetryFake.Calls[1].Args);
        Assert.Equal([retryId, "no"], _factory.RetryFake.Calls[2].Args);
    }

    [Fact]
    public async Task Approve_Takes_No_Body()
    {
        var admin = await _factory.CreateUserAsync();
        var client = BuildClient(admin.Id, admin.SteamId, ["MANAGE_SETTINGS"]);

        await client.PostAsync(Base + SomeId + "/approve", null);

        Assert.Equal("approve", Assert.Single(_factory.RetryFake.Calls).Call);
    }

    [Theory]
    [InlineData(RetryError.Validation, HttpStatusCode.BadRequest, "VALIDATION_ERROR")]
    [InlineData(RetryError.SelfApproval, HttpStatusCode.Forbidden, "SELF_APPROVAL_FORBIDDEN")]
    [InlineData(RetryError.RowNotFound, HttpStatusCode.NotFound, "ROW_NOT_FOUND")]
    [InlineData(RetryError.RetryNotFound, HttpStatusCode.NotFound, "RETRY_NOT_FOUND")]
    [InlineData(RetryError.RowNotOutbound, HttpStatusCode.UnprocessableEntity, "ROW_NOT_OUTBOUND")]
    [InlineData(RetryError.RowTransferUnresolved, HttpStatusCode.UnprocessableEntity, "ROW_TRANSFER_UNRESOLVED")]
    [InlineData(RetryError.HashSucceeded, HttpStatusCode.UnprocessableEntity, "HASH_SUCCEEDED")]
    [InlineData(RetryError.HashNotFound, HttpStatusCode.UnprocessableEntity, "HASH_NOT_FOUND")]
    [InlineData(RetryError.HashNotReverted, HttpStatusCode.UnprocessableEntity, "HASH_NOT_REVERTED")]
    [InlineData(RetryError.RowNotFailed, HttpStatusCode.Conflict, "ROW_NOT_FAILED")]
    [InlineData(RetryError.RowMayHaveLeft, HttpStatusCode.Conflict, "ROW_MAY_HAVE_LEFT")]
    [InlineData(RetryError.RowChanged, HttpStatusCode.Conflict, "ROW_CHANGED")]
    [InlineData(RetryError.RowNoLongerDue, HttpStatusCode.Conflict, "ROW_NO_LONGER_DUE")]
    [InlineData(RetryError.PayoutSuperseded, HttpStatusCode.Conflict, "PAYOUT_SUPERSEDED_BY_REFUND")]
    [InlineData(RetryError.RefundStarted, HttpStatusCode.Conflict, "REFUND_STARTED")]
    [InlineData(RetryError.PayoutMayHaveLeft, HttpStatusCode.Conflict, "PAYOUT_MAY_HAVE_LEFT")]
    [InlineData(RetryError.HashNotFinal, HttpStatusCode.Conflict, "HASH_NOT_FINAL")]
    [InlineData(RetryError.UnmatchedTransferFound, HttpStatusCode.Conflict, "UNMATCHED_TRANSFER_FOUND")]
    [InlineData(RetryError.EvidenceTooEarly, HttpStatusCode.Conflict, "EVIDENCE_TOO_EARLY")]
    [InlineData(RetryError.SignerRecordConflict, HttpStatusCode.Conflict, "SIGNER_RECORD_CONFLICT")]
    [InlineData(RetryError.RetryAlreadyProposed, HttpStatusCode.Conflict, "RETRY_ALREADY_PROPOSED")]
    [InlineData(RetryError.ClosureAlreadyProposed, HttpStatusCode.Conflict, "CLOSURE_ALREADY_PROPOSED")]
    [InlineData(RetryError.RetryNotOpen, HttpStatusCode.Conflict, "RETRY_NOT_OPEN")]
    [InlineData(RetryError.Conflict, HttpStatusCode.Conflict, "RETRY_CONFLICT")]
    [InlineData(RetryError.ChainUnavailable, HttpStatusCode.BadGateway, "CHAIN_SERVICE_UNAVAILABLE")]
    public async Task Every_Refusal_Maps_To_Its_Status_And_Code(RetryError error, HttpStatusCode status, string code)
    {
        var admin = await _factory.CreateUserAsync();
        _factory.RetryFake.Result = RetryResult.Fail(error, "reason text");
        var client = BuildClient(admin.Id, admin.SteamId, ["MANAGE_SETTINGS"]);

        var response = await client.PostAsync(Base + SomeId + "/approve", null);

        Assert.Equal(status, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(code, json.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Every_Retry_Error_Has_A_Row_In_The_Table_Above()
    {
        var mapped = typeof(AdminOutboundRetriesEndpointTests)
            .GetMethod(nameof(Every_Refusal_Maps_To_Its_Status_And_Code))!
            .GetCustomAttributes(typeof(InlineDataAttribute), false)
            .Cast<InlineDataAttribute>()
            .Select(a => (RetryError)a.GetData(null!).Single()[0])
            .ToHashSet();

        Assert.Equal(Enum.GetValues<RetryError>().ToHashSet(), mapped);
    }

    [Fact]
    public async Task Lists_Pass_Their_Filters_Through()
    {
        var admin = await _factory.CreateUserAsync();
        var client = BuildClient(admin.Id, admin.SteamId, ["MANAGE_SETTINGS"]);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Base + "/candidates?network=TRON")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Base + "?status=PROPOSED&network=ETHEREUM")).StatusCode);

        Assert.Equal([BlockchainNetwork.TRON], _factory.RetryFake.Calls[0].Args);
        Assert.Equal([OutboundRowRetryStatus.PROPOSED, BlockchainNetwork.ETHEREUM], _factory.RetryFake.Calls[1].Args);
    }

    [Fact]
    public async Task A_Record_Answers_With_Its_Evidence_As_An_Object()
    {
        var admin = await _factory.CreateUserAsync();
        using var evidence = JsonDocument.Parse("{\"hash\":{\"result\":\"REVERT\"}}");
        _factory.RetryFake.Result = RetryResult.Ok(new RetryDto(
            Guid.NewGuid(), OutboundRowRetryStatus.PROPOSED, BlockchainNetwork.TRON, Guid.NewGuid(), Guid.NewGuid(),
            BlockchainTransactionType.SELLER_PAYOUT, StablecoinType.USDT, StablecoinType.USDT, 49.5m, "TFrom", "TTo",
            BlockchainTransactionStatus.FAILED, "hash", "because", evidence.RootElement, null,
            admin.Id, "Admin", DateTime.UtcNow, null, null, null, null));
        var client = BuildClient(admin.Id, admin.SteamId, ["MANAGE_SETTINGS"]);

        var response = await client.PostAsJsonAsync(Base, new { blockchainTransactionId = Guid.NewGuid(), reason = "x" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("data");
        Assert.Equal("PROPOSED", data.GetProperty("status").GetString());
        Assert.Equal("REVERT",
            data.GetProperty("proposalEvidence").GetProperty("hash").GetProperty("result").GetString());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("decisionEvidence").ValueKind);
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, string method, string url) =>
        method == "GET" ? client.GetAsync(url) : client.PostAsJsonAsync(url, new { });

    private HttpClient BuildClient(Guid userId, string steamId, IReadOnlyList<string> permissions)
    {
        AdminRows.Grant(_factory.Services, userId, AuthRoles.Admin, permissions);
        var handler = new JwtSecurityTokenHandler();
        var claims = new List<Claim>
        {
            new(AuthClaimTypes.UserId, userId.ToString()),
            new(AuthClaimTypes.SteamId, steamId),
            new(AuthClaimTypes.Role, AuthRoles.Admin),
        };
        claims.AddRange(permissions.Select(p => new Claim(AuthClaimTypes.Permission, p)));
        var token = handler.WriteToken(handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "skinora",
            Audience = "skinora-client",
            Subject = new ClaimsIdentity(claims),
            Expires = DateTime.UtcNow.AddMinutes(15),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestSecret)), SecurityAlgorithms.HmacSha256),
        }));
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}
