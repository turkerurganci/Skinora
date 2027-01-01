using Microsoft.Extensions.Logging;
using System.Globalization;
using Skinora.Shared.Enums;
using Skinora.Shared.Sanctions;

namespace Skinora.Auth.Application.SteamAuthentication;

public sealed class SteamAuthenticationPipeline : ISteamAuthenticationPipeline
{
    private readonly ISteamOpenIdValidator _validator;
    private readonly ISteamProfileClient _profileClient;
    private readonly IUserProvisioningService _provisioning;
    private readonly IAccessTokenGenerator _accessTokenGenerator;
    private readonly IRefreshTokenGenerator _refreshTokenGenerator;
    private readonly ILoginAuditService _loginAudit;
    private readonly ILoginRejectionRecorder _rejections;
    private readonly IGeoBlockCheck _geoBlock;
    private readonly IAdminGeoBlockExemption _geoBlockExemption;
    private readonly ISanctionsCheck _sanctions;
    private readonly ISanctionsViolationHandler _sanctionsViolation;
    private readonly IAgeGateCheck _ageGate;
    private readonly IVpnProxyDetector _vpnDetector;
    private readonly ILogger<SteamAuthenticationPipeline> _logger;

    public SteamAuthenticationPipeline(
        ISteamOpenIdValidator validator,
        ISteamProfileClient profileClient,
        IUserProvisioningService provisioning,
        IAccessTokenGenerator accessTokenGenerator,
        IRefreshTokenGenerator refreshTokenGenerator,
        ILoginAuditService loginAudit,
        ILoginRejectionRecorder rejections,
        IGeoBlockCheck geoBlock,
        IAdminGeoBlockExemption geoBlockExemption,
        ISanctionsCheck sanctions,
        ISanctionsViolationHandler sanctionsViolation,
        IAgeGateCheck ageGate,
        IVpnProxyDetector vpnDetector,
        ILogger<SteamAuthenticationPipeline> logger)
    {
        _validator = validator;
        _profileClient = profileClient;
        _provisioning = provisioning;
        _accessTokenGenerator = accessTokenGenerator;
        _refreshTokenGenerator = refreshTokenGenerator;
        _loginAudit = loginAudit;
        _rejections = rejections;
        _geoBlock = geoBlock;
        _geoBlockExemption = geoBlockExemption;
        _sanctions = sanctions;
        _sanctionsViolation = sanctionsViolation;
        _ageGate = ageGate;
        _vpnDetector = vpnDetector;
        _logger = logger;
    }

    public async Task<AuthenticationOutcome> ExecuteAsync(
        IReadOnlyDictionary<string, string> callbackParameters,
        string? ipAddress,
        string? userAgent,
        string? preferredLanguage,
        CancellationToken cancellationToken)
    {
        var validation = await _validator.ValidateAsync(callbackParameters, cancellationToken);
        if (!validation.IsValid || validation.SteamId64 is null)
        {
            _logger.LogWarning("Steam OpenID assertion rejected: {Reason}", validation.FailureReason);
            // No Steam id here: the claimed one was not vouched for by Steam.
            await RecordRejectionAsync(new LoginRejectionEntry(
                LoginRejectionReason.AUTH_FAILED, null, null,
                validation.FailureReason ?? "unknown", ipAddress, userAgent));
            return new AuthenticationOutcome.AuthFailed(validation.FailureReason ?? "unknown");
        }

        var steamId64 = validation.SteamId64;

        var geo = await _geoBlock.EvaluateAsync(ipAddress, cancellationToken);
        // T227 (⚠ GÜVENLİK) — only an account that is an admin right now gets past the block, and
        // only past the block: every check below still runs. Everybody else, a former or a
        // suspended admin included, gets the one answer there is.
        if (geo.IsBlocked && !await _geoBlockExemption.AppliesToAsync(steamId64, cancellationToken))
            return await RefuseForCountryAsync();

        async Task<AuthenticationOutcome> RefuseForCountryAsync()
        {
            await RecordRejectionAsync(new LoginRejectionEntry(
                LoginRejectionReason.GEO_BLOCKED, steamId64, null,
                geo.CountryCode, ipAddress, userAgent));
            return new AuthenticationOutcome.GeoBlocked(geo.CountryCode);
        }

        var sanctions = await _sanctions.EvaluateAsync(steamId64, cancellationToken);
        if (sanctions.IsMatch)
        {
            // T82 — 02 §21.1, 03 §11a.3, 03 §2.1 step 6: mevcut profil
            // adresi yaptırımlı → hesap flag'lenir + aktif işlemler
            // EMERGENCY_HOLD'a alınır. Handler User'ı SteamId üzerinden
            // çözer; yeni kullanıcı (henüz provisioning olmamış) için
            // no-op.
            await _sanctionsViolation.RecordLoginAttemptAsync(
                steamId64, sanctions.MatchedList ?? "UNKNOWN", cancellationToken);

            await RecordRejectionAsync(new LoginRejectionEntry(
                LoginRejectionReason.SANCTIONS_MATCH, steamId64, null,
                sanctions.MatchedList, ipAddress, userAgent));

            return new AuthenticationOutcome.SanctionsMatch(sanctions.MatchedList);
        }

        var profile = await _profileClient.GetPlayerSummaryAsync(steamId64, cancellationToken);

        var age = await _ageGate.EvaluateAsync(profile?.AccountCreatedAt, cancellationToken);
        if (age.IsBlocked)
        {
            await RecordRejectionAsync(new LoginRejectionEntry(
                LoginRejectionReason.AGE_BLOCKED, steamId64, null,
                string.Create(CultureInfo.InvariantCulture,
                    $"accountAgeDays={age.AccountAgeDays};requiredDays={age.RequiredDays}"),
                ipAddress, userAgent));
            return new AuthenticationOutcome.AgeBlocked(age.AccountAgeDays!.Value, age.RequiredDays!.Value);
        }

        // A blocked country never opens an account, not even if the admin's own was deleted
        // since it was looked at above.
        var provisioning = geo.IsBlocked
            ? await _provisioning.UpdateFromSteamLoginAsync(steamId64, profile, cancellationToken)
            : await _provisioning.UpsertFromSteamLoginAsync(
                steamId64, profile, preferredLanguage, cancellationToken);
        if (provisioning is null) return await RefuseForCountryAsync();

        if (provisioning.User.IsDeactivated)
        {
            await RecordRejectionAsync(new LoginRejectionEntry(
                LoginRejectionReason.ACCOUNT_BANNED, steamId64, provisioning.User.Id,
                null, ipAddress, userAgent));
            return new AuthenticationOutcome.AccountBanned(provisioning.User.Id);
        }

        var access = await _accessTokenGenerator.GenerateAsync(
            provisioning.User, cancellationToken);
        if (geo.IsBlocked)
        {
            // T228 — the role was taken away, or the account suspended, since it was looked at
            // above: the token names an ordinary user, who gets the ordinary answer. It is
            // dropped here and no session is opened.
            if (!access.IsAdmin) return await RefuseForCountryAsync();
            await _geoBlockExemption.StageRecordAsync(
                provisioning.User, geo.CountryCode!, ipAddress, cancellationToken);
        }
        // Saves the session, and the record above with it.
        var refresh = await _refreshTokenGenerator.IssueAsync(
            provisioning.User.Id, ipAddress, userAgent, cancellationToken);

        // T83 — Supportive signal only. The detector returns false on any
        // error path, so a torproject outage cannot lock users out.
        var hasVpnSignal = await _vpnDetector.IsVpnOrProxyAsync(ipAddress, cancellationToken);
        if (hasVpnSignal)
            _logger.LogInformation(
                "VPN signal detected for user {UserId} from IP {IpAddress} (supportive only).",
                provisioning.User.Id, ipAddress);

        await _loginAudit.RecordLoginAsync(
            provisioning.User.Id, ipAddress, userAgent, hasVpnSignal, cancellationToken);

        return new AuthenticationOutcome.Success(
            provisioning.User, access, refresh, provisioning.IsNewUser);
    }

    /// <summary>
    /// T172s — monitoring only. The decision is already made when this runs; a
    /// recorder that throws must not turn a refusal into a 500.
    /// </summary>
    private async Task RecordRejectionAsync(LoginRejectionEntry entry)
    {
        try
        {
            await _rejections.RecordAsync(entry);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Refused login ({Reason}) could not be recorded.", entry.Reason);
        }
    }
}
