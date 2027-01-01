using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Persistence;
using Skinora.Shared.Domain;
using Skinora.Users.Domain.Entities;

namespace Skinora.Auth.Application.SteamAuthentication;

public sealed class UserProvisioningService : IUserProvisioningService
{
    private readonly AppDbContext _db;

    public UserProvisioningService(AppDbContext db)
    {
        _db = db;
    }

    public async Task<UserProvisioningResult> UpsertFromSteamLoginAsync(
        string steamId64,
        SteamPlayerSummary? profile,
        string? preferredLanguage,
        CancellationToken cancellationToken)
    {
        var updated = await UpdateFromSteamLoginAsync(steamId64, profile, cancellationToken);
        if (updated is null)
        {
            var created = new User
            {
                Id = Guid.NewGuid(),
                SteamId = steamId64,
                SteamDisplayName = profile?.PersonaName ?? BuildPlaceholderDisplayName(steamId64),
                SteamAvatarUrl = profile?.AvatarFull,
                // 08 §2.2a — Steam'in 15 günlük takas bekleme kapısının verisi.
                // Bu değer girişte ZATEN çekiliyordu (yaş kapısı için) ama
                // hiçbir yere yazılmadan atılıyordu; işlem kapıları da bu yüzden
                // hesabın Steam yaşını hiç göremiyordu
                // (`Prova-LimitedAccountNeverChecked`in ikiz satırı).
                SteamAccountCreatedAt = profile?.AccountCreatedAt,
                // F4 — kullanıcının giriş yaptığı ARAYÜZ dili saklanır.
                // Önceki hâl burada sabit "en" yazıyordu ve bu alan yalnız bir
                // tercih kutusu değil, GİDEN HER MESAJIN dili: bildirimler
                // (platform içi + e-posta + Telegram + Discord), itiraz
                // yazışmaları, yanlış teslimat tırmandırması. Türkçe arayüzde
                // kayıt olan satıcı teslimat süresi uyarısını İngilizce alıyordu
                // ve P2P'de kusur kaçırılan süreye göre atanıyor
                // (UITour-SignupLanguageHardcodedEn).
                PreferredLanguage = SupportedLanguages.NormalizeOrDefault(preferredLanguage),
            };

            _db.Set<User>().Add(created);
            await _db.SaveChangesAsync(cancellationToken);
            return new UserProvisioningResult(created, IsNewUser: true);
        }

        return updated;
    }

    public async Task<UserProvisioningResult?> UpdateFromSteamLoginAsync(
        string steamId64,
        SteamPlayerSummary? profile,
        CancellationToken cancellationToken)
    {
        var existing = await _db.Set<User>()
            .FirstOrDefaultAsync(u => u.SteamId == steamId64, cancellationToken);
        if (existing is null) return null;

        if (profile is not null)
        {
            var changed = false;

            if (!string.IsNullOrWhiteSpace(profile.PersonaName) &&
                existing.SteamDisplayName != profile.PersonaName)
            {
                existing.SteamDisplayName = profile.PersonaName;
                changed = true;
            }

            if (profile.AvatarFull is not null &&
                existing.SteamAvatarUrl != profile.AvatarFull)
            {
                existing.SteamAvatarUrl = profile.AvatarFull;
                changed = true;
            }

            // 08 §2.2a — her girişte tazelenir. Bu, kolon eklenmeden önce
            // sağlanmış kullanıcıların BACKFILL yoludur: değer null kaldığı
            // sürece işlem kapıları 15 günlük koşulu ÖLÇEMEZ ve fail-closed
            // davranır, ilk yeniden girişte kendiliğinden düzelir.
            if (profile.AccountCreatedAt is not null &&
                existing.SteamAccountCreatedAt != profile.AccountCreatedAt)
            {
                existing.SteamAccountCreatedAt = profile.AccountCreatedAt;
                changed = true;
            }

            if (changed)
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
        }

        return new UserProvisioningResult(existing, IsNewUser: false);
    }

    private static string BuildPlaceholderDisplayName(string steamId64)
    {
        var suffix = steamId64.Length > 6 ? steamId64[^6..] : steamId64;
        return $"Steam User {suffix}";
    }
}
