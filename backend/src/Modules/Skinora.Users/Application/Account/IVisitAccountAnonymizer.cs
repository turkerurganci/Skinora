namespace Skinora.Users.Application.Account;

/// <summary>
/// Ports the site-visit cleanup of 06 §6.2 (T172s): when an account is
/// permanently deleted, its visits stop pointing at it. Implemented in
/// <c>Skinora.Platform</c>, which owns the visit tables (same split as
/// <see cref="INotificationAccountAnonymizer"/>).
/// </summary>
public interface IVisitAccountAnonymizer
{
    /// <summary>Unlinks every visit of <paramref name="userId"/>; returns how many.</summary>
    Task<int> AnonymizeAsync(Guid userId, CancellationToken cancellationToken);
}
