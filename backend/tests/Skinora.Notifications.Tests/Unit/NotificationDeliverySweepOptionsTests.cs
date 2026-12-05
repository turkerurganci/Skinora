using Skinora.Notifications.Infrastructure.DeliveryJobs;

namespace Skinora.Notifications.Tests.Unit;

/// <summary>
/// T172e doğrulama tur 2 S4-3 — the sweeper reads the
/// <c>NotificationDeliverySweep__*</c> keys DEPLOY_RUNBOOK §P.8 documents;
/// a renamed key or unit would silently fall back to the default.
/// </summary>
[Trait("Category", "Unit")]
public sealed class NotificationDeliverySweepOptionsTests
{
    [Fact]
    public void Missing_Section_Keeps_The_Documented_Defaults()
    {
        var options = NotificationDeliverySweepOptions.FromConfiguration(_ => null);

        Assert.Equal(TimeSpan.FromMinutes(2), options.MinAge);
        Assert.Equal(TimeSpan.FromHours(12), options.MaxAge);
        Assert.Equal(TimeSpan.FromMinutes(30), options.InterruptedAge);
        Assert.Equal(200, options.BatchSize);
    }

    [Fact]
    public void Each_Key_Is_Read_With_Its_Unit()
    {
        var values = new Dictionary<string, string>
        {
            ["NotificationDeliverySweep:MinAgeSeconds"] = "45",
            ["NotificationDeliverySweep:MaxAgeHours"] = "6",
            ["NotificationDeliverySweep:InterruptedAgeMinutes"] = "20",
            ["NotificationDeliverySweep:BatchSize"] = "50",
        };

        var options = NotificationDeliverySweepOptions.FromConfiguration(
            key => values.TryGetValue(key, out var value) ? value : null);

        Assert.Equal(TimeSpan.FromSeconds(45), options.MinAge);
        Assert.Equal(TimeSpan.FromHours(6), options.MaxAge);
        Assert.Equal(TimeSpan.FromMinutes(20), options.InterruptedAge);
        Assert.Equal(50, options.BatchSize);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("abc")]
    [InlineData("1.5")]
    [InlineData("")]
    public void Invalid_Values_Keep_The_Default(string raw)
    {
        var options = NotificationDeliverySweepOptions.FromConfiguration(_ => raw);

        Assert.Equal(new NotificationDeliverySweepOptions().MinAge, options.MinAge);
        Assert.Equal(new NotificationDeliverySweepOptions().MaxAge, options.MaxAge);
        Assert.Equal(new NotificationDeliverySweepOptions().InterruptedAge, options.InterruptedAge);
        Assert.Equal(new NotificationDeliverySweepOptions().BatchSize, options.BatchSize);
    }
}
