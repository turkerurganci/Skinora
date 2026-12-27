using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Auth.Application.SteamAuthentication;

/// <summary>One refused sign-in, as the pipeline knows it.</summary>
/// <param name="SteamId">Only an id Steam vouched for; null for a failed assertion.</param>
public sealed record LoginRejectionEntry(
    LoginRejectionReason Reason,
    string? SteamId,
    Guid? UserId,
    string? Detail,
    string? IpAddress,
    string? UserAgent);

/// <summary>Writes <see cref="LoginRejection"/> rows — 06 §3.27, T172s.</summary>
public interface ILoginRejectionRecorder
{
    Task RecordAsync(LoginRejectionEntry entry);
}

/// <inheritdoc cref="ILoginRejectionRecorder"/>
/// <remarks>
/// <para>
/// Runs on its own <see cref="AppDbContext"/>: a failed insert must not stay
/// tracked in the login's context, and the login's tracked changes must not be
/// flushed by a monitoring write.
/// </para>
/// <para>
/// Takes no cancellation token on purpose — a caller who hangs up right after
/// being refused is exactly the caller the record is for. The command timeout
/// bounds the wait instead.
/// </para>
/// </remarks>
public sealed class LoginRejectionRecorder : ILoginRejectionRecorder
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(5);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILoginCountryLookup _country;
    private readonly TimeProvider _clock;
    private readonly ILogger<LoginRejectionRecorder> _logger;

    public LoginRejectionRecorder(
        IServiceScopeFactory scopeFactory,
        ILoginCountryLookup country,
        TimeProvider clock,
        ILogger<LoginRejectionRecorder> logger)
    {
        _scopeFactory = scopeFactory;
        _country = country;
        _clock = clock;
        _logger = logger;
    }

    public async Task RecordAsync(LoginRejectionEntry entry)
    {
        try
        {
            var country = _country.Resolve(entry.IpAddress);

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Database.SetCommandTimeout(CommandTimeout);

            var userId = entry.UserId;
            if (userId is null && entry.SteamId is not null)
            {
                userId = await db.Set<User>()
                    .AsNoTracking()
                    .IgnoreQueryFilters()
                    .Where(u => u.SteamId == entry.SteamId)
                    .Select(u => (Guid?)u.Id)
                    .FirstOrDefaultAsync();
            }

            db.Set<LoginRejection>().Add(new LoginRejection
            {
                Reason = entry.Reason,
                SteamId = Truncate(entry.SteamId, LoginRejectionConfiguration.SteamIdMaxLength),
                UserId = userId,
                Detail = Truncate(entry.Detail, LoginRejectionConfiguration.DetailMaxLength),
                IpAddress = Truncate(entry.IpAddress, LoginRejectionConfiguration.IpAddressMaxLength) ?? "unknown",
                CountryCode = country,
                UserAgent = Truncate(entry.UserAgent, LoginRejectionConfiguration.UserAgentMaxLength),
                CreatedAt = _clock.GetUtcNow().UtcDateTime,
            });
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Refused login ({Reason}) could not be recorded.", entry.Reason);
        }
    }

    private static string? Truncate(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Length > max ? value[..max] : value;
}
