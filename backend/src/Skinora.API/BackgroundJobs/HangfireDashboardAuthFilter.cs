using Hangfire.Dashboard;
using Skinora.Auth.Authorization;
using Skinora.Auth.Configuration;

namespace Skinora.API.BackgroundJobs;

/// <summary>
/// Restricts the Hangfire dashboard to authenticated administrators (T09 kabul
/// kriteri "Hangfire dashboard admin auth arkasında mı?").
/// </summary>
/// <remarks>
/// The dashboard is a middleware of its own, outside the endpoint policies, so the
/// filter asks <see cref="ICurrentAdminAuthority"/> itself: any admin role the caller
/// holds in the database at that moment (T227). Anonymous users and authenticated
/// non-admins are refused by Hangfire's pipeline. Same gate as the API's
/// <see cref="AuthPolicies.AdminAccess"/> policy (T06).
/// </remarks>
public sealed class HangfireDashboardAuthFilter : IDashboardAsyncAuthorizationFilter
{
    public async Task<bool> AuthorizeAsync(DashboardContext context)
    {
        var httpContext = context.GetHttpContext();
        if (httpContext.User.Identity is not { IsAuthenticated: true }) return false;

        var current = httpContext.RequestServices.GetRequiredService<ICurrentAdminAuthority>();
        return (await current.GetAsync(httpContext.User, httpContext.RequestAborted)).IsAdmin;
    }
}
