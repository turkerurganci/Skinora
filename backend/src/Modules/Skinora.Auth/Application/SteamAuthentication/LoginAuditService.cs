using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.Auth.Application.SteamAuthentication;

public sealed class LoginAuditService : ILoginAuditService
{
    private readonly AppDbContext _db;
    private readonly ILoginCountryLookup _country;

    public LoginAuditService(AppDbContext db, ILoginCountryLookup country)
    {
        _db = db;
        _country = country;
    }

    public async Task RecordLoginAsync(
        Guid userId,
        string? ipAddress,
        string? userAgent,
        bool hasVpnSignal,
        CancellationToken cancellationToken)
    {
        var entry = new UserLoginLog
        {
            UserId = userId,
            IpAddress = string.IsNullOrWhiteSpace(ipAddress) ? "unknown" : TruncateRequired(ipAddress, 45),
            UserAgent = Truncate(userAgent, 256),
            HasVpnSignal = hasVpnSignal,
            CountryCode = _country.Resolve(ipAddress),
            CreatedAt = DateTime.UtcNow,
        };

        _db.Set<UserLoginLog>().Add(entry);
        await _db.SaveChangesAsync(cancellationToken);
    }

    private static string? Truncate(string? value, int max)
        => string.IsNullOrWhiteSpace(value) ? null : value.Length > max ? value[..max] : value;

    private static string TruncateRequired(string value, int max)
        => value.Length > max ? value[..max] : value;
}
