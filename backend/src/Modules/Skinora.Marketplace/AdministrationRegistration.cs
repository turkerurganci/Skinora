using Microsoft.Extensions.DependencyInjection;

namespace Skinora.Marketplace;

/// <summary>
/// Services of the marketplace's administration. Each area registers in its own file
/// so that tasks running in parallel do not edit the same one (11 §F10 T182 (8)).
/// </summary>
internal static class AdministrationRegistration
{
    public static IServiceCollection AddMarketplaceAdministration(this IServiceCollection services) => services;
}
