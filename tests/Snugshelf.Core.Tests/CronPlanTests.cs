using Snugshelf.Core.Scheduling;

namespace Snugshelf.Core.Tests;

/// <summary>
/// Gemeinsame Cron-Auswertung (M3.5 H-5, Review Restplan M-9): Prüfung beim Speichern, <c>IsDue</c> über die
/// Zeitumstellung in beide Richtungen (Europe/Berlin 2026: 29.03. 02:00 → 03:00, 25.10. 03:00 → 02:00), Zeitzone.
/// </summary>
public sealed class CronPlanTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static DateTimeOffset Utc(int month, int day, int hour, int minute) => new(2026, month, day, hour, minute, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("0 4 * * *", true)]
    [InlineData(" 0 4 * * 1-5 ", true)]
    [InlineData("*/30 * * * * *", false)]
    [InlineData("every day", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Admin_schedules_take_five_fields_only(string? expression, bool valid)
    {
        Assert.Equal(valid, CronPlan.TryParse(expression, out var plan, out var error));
        Assert.Equal(valid, plan is not null);
        Assert.Equal(valid, error is null);
    }

    [Fact]
    public void Host_timers_may_take_seconds()
    {
        Assert.True(CronPlan.TryParse("*/30 * * * * *", out var plan, out _, allowSeconds: true));
        Assert.Equal(Utc(3, 28, 12, 0).AddSeconds(30), plan.Next(Utc(3, 28, 12, 0), TimeZoneInfo.Utc));
        Assert.Throws<FormatException>(() => CronPlan.Parse("not cron"));
    }

    [Fact]
    public void Missing_hour_in_spring_is_due_right_after_the_change()
    {
        // 02:30 gibt es am 29.03. nicht, der Plan wird um 03:00 MESZ (01:00Z) fällig.
        Assert.True(CronPlan.IsDue("30 2 * * *", Berlin, Utc(3, 29, 0, 59), Utc(3, 29, 1, 0)));
        Assert.False(CronPlan.IsDue("30 2 * * *", Berlin, Utc(3, 29, 1, 0), Utc(3, 29, 23, 0)));
    }

    [Fact]
    public void Doubled_hour_in_autumn_is_due_exactly_once()
    {
        // 25.10. 02:30 kommt zweimal (00:30Z MESZ, 01:30Z MEZ), fällig nur beim ersten.
        Assert.True(CronPlan.IsDue("30 2 * * *", Berlin, Utc(10, 25, 0, 29), Utc(10, 25, 0, 30)));
        Assert.False(CronPlan.IsDue("30 2 * * *", Berlin, Utc(10, 25, 0, 30), Utc(10, 25, 23, 0)));
    }

    [Fact]
    public void Empty_or_invalid_expression_is_never_due()
    {
        Assert.False(CronPlan.IsDue(null, Berlin, Utc(1, 1, 0, 0), Utc(12, 31, 0, 0)));
        Assert.False(CronPlan.IsDue("not cron", Berlin, Utc(1, 1, 0, 0), Utc(12, 31, 0, 0)));
        Assert.False(CronPlan.IsDue("0 4 * * *", Berlin, Utc(1, 2, 0, 0), Utc(1, 1, 0, 0)));
    }

    [Fact]
    public void Zone_comes_from_the_setting_then_tz_then_utc()
    {
        var errors = new List<string>();

        Assert.Equal("Europe/Berlin", CronPlan.ResolveZone("Europe/Berlin", "America/New_York", errors)?.Id);
        Assert.Equal("America/New_York", CronPlan.ResolveZone(null, ":America/New_York", errors)?.Id);
        Assert.Equal(TimeZoneInfo.Utc, CronPlan.ResolveZone(" ", null, errors));
        Assert.Empty(errors);
        Assert.Null(CronPlan.ResolveZone("Not/AZone", null, errors));
        Assert.Single(errors);
        Assert.Equal(TimeZoneInfo.Utc, CronPlan.Zone("Not/AZone"));
    }
}
