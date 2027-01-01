using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Skinora.API.Controllers;
using Skinora.API.Services;
using Skinora.Auth.Configuration;
using Skinora.Platform.Application.Settings;
using Skinora.Shared.Models;

namespace Skinora.API.Tests.Unit.Controllers;

/// <summary>
/// T229 — an admin whose change loses to another admin's reads a 409 with its own
/// code on every path that writes the maintenance settings (07 §9.9, §9.31), not
/// a general server error.
/// </summary>
[Trait("Category", "Unit")]
public sealed class SettingConflictResponseTests
{
    [Fact]
    public async Task Opening_Maintenance_Returns_409()
    {
        var service = new Mock<IAdminMaintenanceService>();
        service.Setup(s => s.FreezeAsync(
                It.IsAny<Guid>(), It.IsAny<MaintenanceFreezeRequest>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(MaintenanceOperationOutcome.SettingsChanged());

        AssertConflict(await SignedIn(new AdminMaintenanceController(service.Object))
            .Freeze(new MaintenanceFreezeRequest("STEAM_OUTAGE", null, null), CancellationToken.None));
    }

    [Fact]
    public async Task Closing_Maintenance_Returns_409()
    {
        var service = new Mock<IAdminMaintenanceService>();
        service.Setup(s => s.ResumeAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(MaintenanceOperationOutcome.SettingsChanged());

        AssertConflict(await SignedIn(new AdminMaintenanceController(service.Object)).Resume(CancellationToken.None));
    }

    [Fact]
    public async Task Editing_A_Setting_Returns_409()
    {
        const string key = "platform.maintenance.active";
        var settings = new Mock<ISystemSettingsService>();
        settings.Setup(s => s.UpdateAsync(
                key, It.IsAny<UpdateSettingRequest>(), It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UpdateSettingOutcome.ChangedConcurrently(key));
        var maintenance = new Mock<IAdminMaintenanceService>();

        AssertConflict(await SignedIn(NewAdminController(settings.Object, maintenance.Object))
            .UpdateSetting(key, new UpdateSettingRequest("true"), CancellationToken.None));
        maintenance.Verify(m => m.RefreshPublicStateAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    private static void AssertConflict(IActionResult result)
    {
        var answer = Assert.IsAssignableFrom<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status409Conflict, answer.StatusCode);
        Assert.Equal("SETTING_CHANGED_CONCURRENTLY", Assert.IsType<ApiResponse<object>>(answer.Value).Error!.Code);
    }

    /// <summary>The other dependencies are not touched by this endpoint.</summary>
    private static AdminController NewAdminController(
        ISystemSettingsService settings, IAdminMaintenanceService maintenance)
    {
        var constructor = Assert.Single(typeof(AdminController).GetConstructors());
        return (AdminController)constructor.Invoke(constructor.GetParameters()
            .Select(p => p.ParameterType == typeof(ISystemSettingsService) ? settings
                : p.ParameterType == typeof(IAdminMaintenanceService) ? maintenance
                : (object?)null)
            .ToArray());
    }

    private static T SignedIn<T>(T controller) where T : ControllerBase
    {
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(AuthClaimTypes.UserId, Guid.NewGuid().ToString())], "test")),
            },
        };
        return controller;
    }
}
