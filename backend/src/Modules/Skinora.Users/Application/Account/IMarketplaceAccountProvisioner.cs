namespace Skinora.Users.Application.Account;

/// <summary>
/// T182 (05 §12.2 row 28) — lets the marketplace open its row for a new user in
/// the same save as the user itself. Implemented by <c>Skinora.Marketplace</c>;
/// no other module references that one, so callers take this port as an optional
/// constructor parameter and fall back to <see cref="NoMarketplaceAccountProvisioner"/>.
/// </summary>
public interface IMarketplaceAccountProvisioner
{
    /// <summary>
    /// Adds the row to the caller's <c>DbContext</c> without saving. The caller's
    /// next save writes both rows or neither.
    /// </summary>
    void StageForNewUser(Guid userId);
}

/// <summary>Does nothing: the marketplace is not wired in.</summary>
public sealed class NoMarketplaceAccountProvisioner : IMarketplaceAccountProvisioner
{
    public static readonly NoMarketplaceAccountProvisioner Instance = new();

    private NoMarketplaceAccountProvisioner() { }

    public void StageForNewUser(Guid userId) { }
}
