using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Skinora.Auth.Application.SteamAuthentication;
using Skinora.Auth.Configuration;
using Skinora.Auth.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Sanctions;
using Skinora.Users.Domain.Entities;

namespace Skinora.Auth.Tests.Unit;

public class SteamAuthenticationPipelineTests
{
    private const string SteamId = "76561198000000042";

    private readonly Mock<ISteamOpenIdValidator> _validator = new();
    private readonly Mock<ISteamProfileClient> _profile = new();
    private readonly Mock<IUserProvisioningService> _provisioning = new();
    private readonly Mock<IAccessTokenGenerator> _access = new();
    private readonly Mock<IRefreshTokenGenerator> _refresh = new();
    private readonly Mock<ILoginAuditService> _audit = new();
    private readonly Mock<ILoginRejectionRecorder> _rejections = new();
    private readonly Mock<IGeoBlockCheck> _geo = new();
    private readonly Mock<IAdminGeoBlockExemption> _geoExemption = new();
    private readonly Mock<ISanctionsCheck> _sanctions = new();
    private readonly Mock<ISanctionsViolationHandler> _sanctionsViolation = new();
    private readonly Mock<IAgeGateCheck> _ageGate = new();
    private readonly Mock<IVpnProxyDetector> _vpnDetector = new();

    private readonly ILogger<SteamAuthenticationPipeline> _logger =
        NullLogger<SteamAuthenticationPipeline>.Instance;

    private SteamAuthenticationPipeline BuildPipeline()
    {
        _ageGate.Setup(a => a.EvaluateAsync(It.IsAny<DateTime?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AgeGateDecision.Allowed());
        return new(_validator.Object, _profile.Object, _provisioning.Object,
            _access.Object, _refresh.Object, _audit.Object, _rejections.Object,
            _geo.Object, _geoExemption.Object, _sanctions.Object, _sanctionsViolation.Object,
            _ageGate.Object, _vpnDetector.Object, _logger);
    }

    private static Dictionary<string, string> ValidCallback() => new()
    {
        ["openid.mode"] = "id_res",
        ["openid.claimed_id"] = $"https://steamcommunity.com/openid/id/{SteamId}",
    };

    [Fact]
    public async Task ExecuteAsync_InvalidAssertion_ReturnsAuthFailed()
    {
        _validator.Setup(v => v.ValidateAsync(It.IsAny<IReadOnlyDictionary<string, string>>(), default))
            .ReturnsAsync(SteamOpenIdValidationResult.Failure("is_valid:false"));

        var result = await BuildPipeline().ExecuteAsync(ValidCallback(), "1.2.3.4", "agent", null, default);

        Assert.IsType<AuthenticationOutcome.AuthFailed>(result);
        _provisioning.VerifyNoOtherCalls();
        _access.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExecuteAsync_GeoBlocked_ReturnsGeoBlockedAndSkipsProvisioning()
    {
        StubValidAssertion();
        _geo.Setup(g => g.EvaluateAsync(It.IsAny<string?>(), default))
            .ReturnsAsync(GeoBlockDecision.Blocked("XX"));

        var result = await BuildPipeline().ExecuteAsync(ValidCallback(), "1.2.3.4", null, null, default);

        var blocked = Assert.IsType<AuthenticationOutcome.GeoBlocked>(result);
        Assert.Equal("XX", blocked.CountryCode);
        _provisioning.Verify(p => p.UpsertFromSteamLoginAsync(
            It.IsAny<string>(), It.IsAny<SteamPlayerSummary?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>T227 — the record is staged before the save that opens the session, not after it.</summary>
    [Fact]
    public async Task ExecuteAsync_ExemptAdmin_IsRecordedInTheSaveThatOpensTheSession()
    {
        StubValidAssertion();
        StubExemptAdmin();
        var admin = new User { Id = Guid.NewGuid(), SteamId = SteamId };
        _provisioning.Setup(p => p.UpdateFromSteamLoginAsync(SteamId, It.IsAny<SteamPlayerSummary?>(), default))
            .ReturnsAsync(new UserProvisioningResult(admin, IsNewUser: false));
        _access.Setup(a => a.GenerateAsync(admin, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GeneratedAccessToken("access.jwt", DateTime.UtcNow.AddMinutes(15), AuthRoles.Admin));
        var steps = new List<string>();
        _geoExemption.Setup(e => e.StageRecordAsync(admin, "XX", "1.2.3.4", default))
            .Callback(() => steps.Add("record")).Returns(Task.CompletedTask);
        _refresh.Setup(r => r.IssueAsync(admin.Id, "1.2.3.4", null, default))
            .Callback(() => steps.Add("session"))
            .ReturnsAsync(new GeneratedRefreshToken(new RefreshToken(), "refresh-plain", DateTime.UtcNow.AddDays(7)));

        var result = await BuildPipeline().ExecuteAsync(ValidCallback(), "1.2.3.4", null, null, default);

        Assert.IsType<AuthenticationOutcome.Success>(result);
        Assert.Equal(["record", "session"], steps);
    }

    /// <summary>T227 — deleted while signing in: a blocked country opens no account in its place.</summary>
    [Fact]
    public async Task ExecuteAsync_ExemptAdminDeletedMeanwhile_IsRefusedAndNoAccountIsOpened()
    {
        StubValidAssertion();
        StubExemptAdmin();

        var result = await BuildPipeline().ExecuteAsync(ValidCallback(), "1.2.3.4", null, null, default);

        Assert.IsType<AuthenticationOutcome.GeoBlocked>(result);
        Assert.Equal(LoginRejectionReason.GEO_BLOCKED,
            Assert.IsType<LoginRejectionEntry>(Assert.Single(_rejections.Invocations).Arguments[0]).Reason);
        _provisioning.Verify(p => p.UpsertFromSteamLoginAsync(
            It.IsAny<string>(), It.IsAny<SteamPlayerSummary?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _refresh.VerifyNoOtherCalls();
    }

    /// <summary>
    /// T228 (T227 validation, S4-2) — the role is taken away, or the account suspended, while Steam
    /// is asked for the profile. The token then names an ordinary user, and an ordinary user gets
    /// the country refusal: no session, no exemption record.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_ExemptAdminLosesTheRoleMeanwhile_IsRefusedLikeAnybodyElse()
    {
        StubValidAssertion();
        StubExemptAdmin();
        var user = new User { Id = Guid.NewGuid(), SteamId = SteamId };
        _provisioning.Setup(p => p.UpdateFromSteamLoginAsync(SteamId, It.IsAny<SteamPlayerSummary?>(), default))
            .ReturnsAsync(new UserProvisioningResult(user, IsNewUser: false));
        var noAuthority = new Mock<IAdminAuthorityResolver>();
        noAuthority.Setup(r => r.ResolveAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(AdminAuthority.None);
        var tokens = new AccessTokenGenerator(
            Options.Create(new JwtSettings { Secret = new string('k', 64), Issuer = "i", Audience = "a" }), noAuthority.Object);
        _access.Setup(a => a.GenerateAsync(user, It.IsAny<CancellationToken>()))
            .Returns((User u, CancellationToken ct) => tokens.GenerateAsync(u, ct));
        _refresh.Setup(r => r.IssueAsync(user.Id, "1.2.3.4", null, default))
            .ReturnsAsync(new GeneratedRefreshToken(new RefreshToken(), "refresh-plain", DateTime.UtcNow.AddDays(7)));

        var result = await BuildPipeline().ExecuteAsync(ValidCallback(), "1.2.3.4", null, null, default);

        Assert.Equal("XX", Assert.IsType<AuthenticationOutcome.GeoBlocked>(result).CountryCode);
        Assert.Equal(LoginRejectionReason.GEO_BLOCKED,
            Assert.IsType<LoginRejectionEntry>(Assert.Single(_rejections.Invocations).Arguments[0]).Reason);
        _geoExemption.Verify(e => e.StageRecordAsync(
            It.IsAny<User>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        _refresh.VerifyNoOtherCalls();
        _audit.VerifyNoOtherCalls();
    }

    private void StubExemptAdmin()
    {
        _geo.Setup(g => g.EvaluateAsync(It.IsAny<string?>(), default)).ReturnsAsync(GeoBlockDecision.Blocked("XX"));
        _geoExemption.Setup(e => e.AppliesToAsync(SteamId, default)).ReturnsAsync(true);
        _sanctions.Setup(s => s.EvaluateAsync(SteamId, default)).ReturnsAsync(SanctionsDecision.NoMatch());
    }

    [Fact]
    public async Task ExecuteAsync_SanctionsMatch_ReturnsSanctionsMatchAndSkipsProvisioning()
    {
        StubValidAssertion();
        _geo.Setup(g => g.EvaluateAsync(It.IsAny<string?>(), default))
            .ReturnsAsync(GeoBlockDecision.Allowed());
        _sanctions.Setup(s => s.EvaluateAsync(SteamId, default))
            .ReturnsAsync(SanctionsDecision.Match("OFAC"));

        var result = await BuildPipeline().ExecuteAsync(ValidCallback(), null, null, null, default);

        var match = Assert.IsType<AuthenticationOutcome.SanctionsMatch>(result);
        Assert.Equal("OFAC", match.List);
        _provisioning.Verify(p => p.UpsertFromSteamLoginAsync(
            It.IsAny<string>(), It.IsAny<SteamPlayerSummary?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ExecuteAsync_AgeGateBlocked_ReturnsAgeBlockedAndSkipsProvisioning()
    {
        StubValidAssertion();
        _geo.Setup(g => g.EvaluateAsync(It.IsAny<string?>(), default))
            .ReturnsAsync(GeoBlockDecision.Allowed());
        _sanctions.Setup(s => s.EvaluateAsync(SteamId, default))
            .ReturnsAsync(SanctionsDecision.NoMatch());

        var youngCreated = DateTime.UtcNow.AddDays(-5);
        _profile.Setup(p => p.GetPlayerSummaryAsync(SteamId, default))
            .ReturnsAsync(new SteamPlayerSummary(SteamId, "Persona", null, youngCreated));

        _ageGate.Setup(a => a.EvaluateAsync(youngCreated, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AgeGateDecision.Blocked(accountAgeDays: 5, requiredDays: 30));

        var result = await new SteamAuthenticationPipeline(
            _validator.Object, _profile.Object, _provisioning.Object,
            _access.Object, _refresh.Object, _audit.Object, _rejections.Object,
            _geo.Object, _geoExemption.Object, _sanctions.Object, _sanctionsViolation.Object,
            _ageGate.Object, _vpnDetector.Object, _logger)
            .ExecuteAsync(ValidCallback(), null, null, null, default);

        var blocked = Assert.IsType<AuthenticationOutcome.AgeBlocked>(result);
        Assert.Equal(5, blocked.AccountAgeDays);
        Assert.Equal(30, blocked.RequiredDays);
        _provisioning.Verify(p => p.UpsertFromSteamLoginAsync(
            It.IsAny<string>(), It.IsAny<SteamPlayerSummary?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ExecuteAsync_DeactivatedUser_ReturnsAccountBannedAndSkipsTokenIssuance()
    {
        StubValidAssertion();
        _geo.Setup(g => g.EvaluateAsync(It.IsAny<string?>(), default))
            .ReturnsAsync(GeoBlockDecision.Allowed());
        _sanctions.Setup(s => s.EvaluateAsync(SteamId, default))
            .ReturnsAsync(SanctionsDecision.NoMatch());

        var bannedUser = new User { Id = Guid.NewGuid(), SteamId = SteamId, IsDeactivated = true };
        _provisioning.Setup(p => p.UpsertFromSteamLoginAsync(SteamId, It.IsAny<SteamPlayerSummary?>(), It.IsAny<string?>(), default))
            .ReturnsAsync(new UserProvisioningResult(bannedUser, IsNewUser: false));

        var result = await BuildPipeline().ExecuteAsync(ValidCallback(), null, null, null, default);

        Assert.IsType<AuthenticationOutcome.AccountBanned>(result);
        _access.Verify(a => a.GenerateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _refresh.Verify(r => r.IssueAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string?>(), default),
            Times.Never);
        _audit.Verify(a => a.RecordLoginAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<bool>(), default),
            Times.Never);
    }

    [Fact]
    public async Task ExecuteAsync_NewUser_ReturnsSuccessWithIsNewUserTrue()
    {
        await RunHappyPath(isNewUser: true);
    }

    [Fact]
    public async Task ExecuteAsync_ExistingUser_ReturnsSuccessWithIsNewUserFalse()
    {
        await RunHappyPath(isNewUser: false);
    }

    [Fact]
    public async Task ExecuteAsync_VpnSignalDetected_StillSucceedsButRecordsFlag()
    {
        // T83 — supportive signal must not block login. The pipeline records
        // the flag via ILoginAuditService for future fraud rules.
        StubValidAssertion();
        _geo.Setup(g => g.EvaluateAsync(It.IsAny<string?>(), default))
            .ReturnsAsync(GeoBlockDecision.Allowed());
        _sanctions.Setup(s => s.EvaluateAsync(SteamId, default))
            .ReturnsAsync(SanctionsDecision.NoMatch());

        var profile = new SteamPlayerSummary(SteamId, "Persona", null, null);
        _profile.Setup(p => p.GetPlayerSummaryAsync(SteamId, default))
            .ReturnsAsync(profile);

        var user = new User { Id = Guid.NewGuid(), SteamId = SteamId };
        _provisioning.Setup(p => p.UpsertFromSteamLoginAsync(SteamId, profile, It.IsAny<string?>(), default))
            .ReturnsAsync(new UserProvisioningResult(user, IsNewUser: true));

        _access.Setup(a => a.GenerateAsync(user, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GeneratedAccessToken("access.jwt", DateTime.UtcNow.AddMinutes(15)));

        _refresh.Setup(r => r.IssueAsync(user.Id, "9.9.9.9", "agent", default))
            .ReturnsAsync(new GeneratedRefreshToken(
                new RefreshToken { Id = Guid.NewGuid(), UserId = user.Id },
                "refresh-plain",
                DateTime.UtcNow.AddDays(7)));

        _vpnDetector.Setup(v => v.IsVpnOrProxyAsync("9.9.9.9", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await BuildPipeline().ExecuteAsync(ValidCallback(), "9.9.9.9", "agent", null, default);

        Assert.IsType<AuthenticationOutcome.Success>(result);
        _audit.Verify(a => a.RecordLoginAsync(user.Id, "9.9.9.9", "agent", true, default), Times.Once);
    }

    private async Task RunHappyPath(bool isNewUser)
    {
        StubValidAssertion();
        _geo.Setup(g => g.EvaluateAsync(It.IsAny<string?>(), default))
            .ReturnsAsync(GeoBlockDecision.Allowed());
        _sanctions.Setup(s => s.EvaluateAsync(SteamId, default))
            .ReturnsAsync(SanctionsDecision.NoMatch());

        var profile = new SteamPlayerSummary(SteamId, "Persona", "avatar-url", null);
        _profile.Setup(p => p.GetPlayerSummaryAsync(SteamId, default))
            .ReturnsAsync(profile);

        var user = new User { Id = Guid.NewGuid(), SteamId = SteamId, SteamDisplayName = "Persona" };
        _provisioning.Setup(p => p.UpsertFromSteamLoginAsync(SteamId, profile, It.IsAny<string?>(), default))
            .ReturnsAsync(new UserProvisioningResult(user, isNewUser));

        var accessToken = new GeneratedAccessToken("access.jwt", DateTime.UtcNow.AddMinutes(15));
        _access.Setup(a => a.GenerateAsync(user, It.IsAny<CancellationToken>()))
            .ReturnsAsync(accessToken);

        var refreshEntity = new RefreshToken { Id = Guid.NewGuid(), UserId = user.Id };
        var refreshToken = new GeneratedRefreshToken(refreshEntity, "refresh-plain",
            DateTime.UtcNow.AddDays(7));
        _refresh.Setup(r => r.IssueAsync(user.Id, "1.2.3.4", "agent", default))
            .ReturnsAsync(refreshToken);

        var result = await BuildPipeline().ExecuteAsync(ValidCallback(), "1.2.3.4", "agent", null, default);

        var success = Assert.IsType<AuthenticationOutcome.Success>(result);
        Assert.Equal(user, success.User);
        Assert.Equal(accessToken, success.AccessToken);
        Assert.Equal(refreshToken, success.RefreshToken);
        Assert.Equal(isNewUser, success.IsNewUser);
        _audit.Verify(a => a.RecordLoginAsync(user.Id, "1.2.3.4", "agent", false, default), Times.Once);
    }

    // ---------- T172s — refused logins are recorded ----------

    [Theory]
    [InlineData(LoginRejectionReason.AUTH_FAILED)]
    [InlineData(LoginRejectionReason.GEO_BLOCKED)]
    [InlineData(LoginRejectionReason.SANCTIONS_MATCH)]
    [InlineData(LoginRejectionReason.AGE_BLOCKED)]
    [InlineData(LoginRejectionReason.ACCOUNT_BANNED)]
    public async Task ExecuteAsync_Refusal_RecordsReasonAndIdentity(LoginRejectionReason reason)
    {
        var bannedUser = StubRefusal(reason);

        await BuildRefusingPipeline().ExecuteAsync(ValidCallback(), "1.2.3.4", "agent", null, default);

        var entry = Assert.IsType<LoginRejectionEntry>(Assert.Single(_rejections.Invocations).Arguments[0]);
        Assert.Equal(reason, entry.Reason);
        Assert.Equal("1.2.3.4", entry.IpAddress);
        Assert.Equal("agent", entry.UserAgent);
        // An id Steam did not vouch for is only a claim and is not kept.
        Assert.Equal(reason == LoginRejectionReason.AUTH_FAILED ? null : SteamId, entry.SteamId);
        Assert.Equal(reason == LoginRejectionReason.ACCOUNT_BANNED ? bannedUser : null, entry.UserId);
        Assert.Equal(reason switch
        {
            LoginRejectionReason.AUTH_FAILED => "is_valid:false",
            LoginRejectionReason.GEO_BLOCKED => "XX",
            LoginRejectionReason.SANCTIONS_MATCH => "OFAC",
            LoginRejectionReason.AGE_BLOCKED => "accountAgeDays=5;requiredDays=30",
            _ => null,
        }, entry.Detail);
    }

    [Theory]
    [InlineData(LoginRejectionReason.AUTH_FAILED)]
    [InlineData(LoginRejectionReason.GEO_BLOCKED)]
    [InlineData(LoginRejectionReason.SANCTIONS_MATCH)]
    [InlineData(LoginRejectionReason.AGE_BLOCKED)]
    [InlineData(LoginRejectionReason.ACCOUNT_BANNED)]
    public async Task ExecuteAsync_RecorderThrows_AnswerIsTheSame(LoginRejectionReason reason)
    {
        StubRefusal(reason);
        var expected = await BuildRefusingPipeline().ExecuteAsync(ValidCallback(), "1.2.3.4", "agent", null, default);

        _rejections.Setup(r => r.RecordAsync(It.IsAny<LoginRejectionEntry>()))
            .ThrowsAsync(new InvalidOperationException("database is down"));
        var actual = await BuildRefusingPipeline().ExecuteAsync(ValidCallback(), "1.2.3.4", "agent", null, default);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task ExecuteAsync_Success_RecordsNoRejection()
    {
        await RunHappyPath(isNewUser: false);

        _rejections.VerifyNoOtherCalls();
    }

    private Guid StubRefusal(LoginRejectionReason reason)
    {
        var bannedUserId = Guid.NewGuid();
        if (reason == LoginRejectionReason.AUTH_FAILED)
        {
            _validator.Setup(v => v.ValidateAsync(It.IsAny<IReadOnlyDictionary<string, string>>(), default))
                .ReturnsAsync(SteamOpenIdValidationResult.Failure("is_valid:false"));
        }
        else
        {
            StubValidAssertion();
        }
        _geo.Setup(g => g.EvaluateAsync(It.IsAny<string?>(), default)).ReturnsAsync(
            reason == LoginRejectionReason.GEO_BLOCKED ? GeoBlockDecision.Blocked("XX") : GeoBlockDecision.Allowed());
        _sanctions.Setup(s => s.EvaluateAsync(SteamId, default)).ReturnsAsync(
            reason == LoginRejectionReason.SANCTIONS_MATCH ? SanctionsDecision.Match("OFAC") : SanctionsDecision.NoMatch());
        _ageGate.Setup(a => a.EvaluateAsync(It.IsAny<DateTime?>(), It.IsAny<CancellationToken>())).ReturnsAsync(
            reason == LoginRejectionReason.AGE_BLOCKED
                ? AgeGateDecision.Blocked(accountAgeDays: 5, requiredDays: 30)
                : AgeGateDecision.Allowed());
        _provisioning.Setup(p => p.UpsertFromSteamLoginAsync(
                SteamId, It.IsAny<SteamPlayerSummary?>(), It.IsAny<string?>(), default))
            .ReturnsAsync(new UserProvisioningResult(
                new User { Id = bannedUserId, SteamId = SteamId, IsDeactivated = true }, IsNewUser: false));
        return bannedUserId;
    }

    /// <summary><see cref="BuildPipeline"/> without its always-allowing age gate.</summary>
    private SteamAuthenticationPipeline BuildRefusingPipeline() =>
        new(_validator.Object, _profile.Object, _provisioning.Object,
            _access.Object, _refresh.Object, _audit.Object, _rejections.Object,
            _geo.Object, _geoExemption.Object, _sanctions.Object, _sanctionsViolation.Object,
            _ageGate.Object, _vpnDetector.Object, _logger);

    private void StubValidAssertion()
    {
        _validator.Setup(v => v.ValidateAsync(It.IsAny<IReadOnlyDictionary<string, string>>(), default))
            .ReturnsAsync(SteamOpenIdValidationResult.Success(SteamId));
    }
}
