using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Configuration;
using Snugshelf.Server.Timers;

namespace Snugshelf.Server.Tests;

/// <summary>
/// Zeitpläne in <c>Server:TimeZone</c> über die Zeitumstellung (ARCHITECTURE §9 „Zeitzone“): In der doppelten Stunde
/// (Winterzeit) genau ein Lauf, in der fehlenden Stunde (Sommerzeit) einer direkt nach der Umstellung. Geprüft mit
/// <c>Jobs:NightlyCron</c> in der jeweiligen Stunde, Europe/Berlin 2026: 29.03. 02:00 → 03:00, 25.10. 03:00 → 02:00.
/// </summary>
public sealed class TimerTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    /// <summary>02:30 liegt an beiden Umstellungstagen in der betroffenen Stunde.</summary>
    private static readonly string NightlyInDstHour = new JobsSettings { NightlyCron = "30 2 * * *" }.NightlyCron;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Utc(int month, int day, int hour, int minute) => new(2026, month, day, hour, minute, 0, TimeSpan.Zero);

    private static List<DateTimeOffset> Occurrences(CronSchedule schedule, DateTimeOffset from, DateTimeOffset to)
    {
        var result = new List<DateTimeOffset>();
        var current = from;
        while (schedule.Next(current) is { } next && next < to)
        {
            result.Add(next);
            current = next;
        }
        return result;
    }

    [Fact]
    public void Six_fields_schedule_with_seconds()
    {
        var schedule = CronSchedule.Parse("*/30 * * * * *", TimeZoneInfo.Utc);

        Assert.Equal(Utc(3, 28, 12, 0).AddSeconds(30), schedule.Next(Utc(3, 28, 12, 0)));
    }

    [Fact]
    public void Missing_hour_in_spring_runs_right_after_the_change()
    {
        var schedule = CronSchedule.Parse(NightlyInDstHour, Berlin);

        var runs = Occurrences(schedule, Utc(3, 28, 12, 0), Utc(3, 30, 12, 0));

        // 28.03. 02:30 MEZ kommt vor dem Start, 29.03. 03:00 MESZ = 01:00Z, 30.03. 02:30 MESZ = 00:30Z.
        Assert.Equal([Utc(3, 29, 1, 0), Utc(3, 30, 0, 30)], runs);
    }

    [Fact]
    public void Doubled_hour_in_autumn_runs_exactly_once()
    {
        var schedule = CronSchedule.Parse(NightlyInDstHour, Berlin);

        var runs = Occurrences(schedule, Utc(10, 24, 12, 0), Utc(10, 26, 12, 0));

        // 25.10. 02:30 gibt es zweimal (00:30Z MESZ, 01:30Z MEZ), es zählt nur der erste. 26.10. 02:30 MEZ = 01:30Z.
        Assert.Equal([Utc(10, 25, 0, 30), Utc(10, 26, 1, 30)], runs);
    }

    [Fact]
    public void Default_nightly_cron_is_three_in_the_morning_server_time()
    {
        var schedule = CronSchedule.Parse(new JobsSettings().NightlyCron, Berlin);

        Assert.Equal(Utc(11, 19, 2, 0), schedule.Next(Utc(11, 18, 12, 0)));
    }

    [Fact]
    public void Utc_zone_ignores_daylight_saving()
    {
        var schedule = CronSchedule.Parse(NightlyInDstHour, TimeZoneInfo.Utc);

        Assert.Equal(Utc(3, 29, 2, 30), schedule.Next(Utc(3, 29, 0, 0)));
    }

    private sealed class CountingTimer(string cron) : IScheduledTimer
    {
        private int _runs;

        public string Name => "test";

        public string Cron => cron;

        public int Runs => Volatile.Read(ref _runs);

        public Func<Task>? OnRun { get; init; }

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _runs);
            if (OnRun is not null)
                await OnRun();
        }
    }

    private static async Task WaitForAsync(Func<bool> condition, string what)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            if (timeout.IsCancellationRequested)
                Assert.Fail($"timed out waiting for {what}");
            await Task.Delay(5, CancellationToken.None);
        }
    }

    /// <summary>
    /// Lässt die Uhr minutenweise laufen, bis <paramref name="condition"/> gilt. Schrittweise, weil der Scheduler sein
    /// Warten erst nach dem Planen anlegt: Ein Sprung genau auf den Zeitpunkt könnte davor liegen und nie auslösen.
    /// </summary>
    private static async Task AdvanceUntilAsync(FakeTimeProvider time, Func<bool> condition, DateTimeOffset limit, string what)
    {
        while (!condition())
        {
            if (time.GetUtcNow() >= limit)
                Assert.Fail($"{what} did not happen before {limit:O}");
            time.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(2, Ct);
        }
    }

    private static async Task AdvanceToAsync(FakeTimeProvider time, DateTimeOffset target)
    {
        while (time.GetUtcNow() < target)
        {
            time.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(2, Ct);
        }
    }

    private static TimerScheduler Scheduler(IScheduledTimer timer, FakeTimeProvider time) =>
        new([timer], Berlin, time, NullLogger<TimerScheduler>.Instance);

    private sealed class RecordingTime(DateTimeOffset start) : FakeTimeProvider(start)
    {
        public ConcurrentQueue<TimeSpan> Waits { get; } = new();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            Waits.Enqueue(dueTime);
            return timer;
        }
    }

    /// <summary>Task.Delay cuts a remainder below 1 ms to 0 and completes at once, so the scheduler would spin until the clock moves.</summary>
    [Fact]
    public async Task Scheduler_waits_a_whole_millisecond_for_a_remainder_below_one()
    {
        var time = new RecordingTime(Utc(3, 28, 12, 1).AddTicks(-1550));
        var timer = new CountingTimer("* * * * *");
        using var scheduler = Scheduler(timer, time);
        await scheduler.StartAsync(Ct);

        await WaitForAsync(() => !time.Waits.IsEmpty, "the wait");
        Assert.Equal([TimeSpan.FromMilliseconds(1)], time.Waits);
        Assert.Equal(0, timer.Runs);

        time.Advance(TimeSpan.FromMilliseconds(1));
        await WaitForAsync(() => timer.Runs == 1, "the run");
        await scheduler.StopAsync(Ct);
    }

    [Fact]
    public async Task Scheduler_runs_once_in_the_doubled_hour()
    {
        var time = new FakeTimeProvider(Utc(10, 24, 22, 0));
        var timer = new CountingTimer(NightlyInDstHour);
        using var scheduler = Scheduler(timer, time);
        await scheduler.StartAsync(Ct);

        await WaitForAsync(() => scheduler.NextRuns.GetValueOrDefault("test") == Utc(10, 25, 0, 30), "first plan");
        await AdvanceUntilAsync(time, () => timer.Runs == 1, Utc(10, 25, 0, 35), "first run");

        // Nach dem Lauf in der Sommerzeit-Hälfte steht der nächste am Folgetag, nicht in der Winterzeit-Hälfte.
        await WaitForAsync(() => scheduler.NextRuns["test"] == Utc(10, 26, 1, 30), "next plan");
        await AdvanceToAsync(time, Utc(10, 25, 3, 0));
        Assert.Equal(1, timer.Runs);
        await scheduler.StopAsync(Ct);
    }

    [Fact]
    public async Task Scheduler_runs_right_after_the_missing_hour()
    {
        var time = new FakeTimeProvider(Utc(3, 28, 23, 0));
        var timer = new CountingTimer(NightlyInDstHour);
        using var scheduler = Scheduler(timer, time);
        await scheduler.StartAsync(Ct);

        await WaitForAsync(() => scheduler.NextRuns.GetValueOrDefault("test") == Utc(3, 29, 1, 0), "plan at 03:00 CEST");
        await AdvanceUntilAsync(time, () => timer.Runs == 1, Utc(3, 29, 1, 5), "run after the change");

        await WaitForAsync(() => scheduler.NextRuns["test"] == Utc(3, 30, 0, 30), "next plan");
        await scheduler.StopAsync(Ct);
    }

    [Fact]
    public async Task Failing_run_keeps_the_timer_alive()
    {
        var time = new FakeTimeProvider(Utc(6, 1, 0, 0));
        var timer = new CountingTimer("* * * * *") { OnRun = () => throw new InvalidOperationException("boom") };
        using var scheduler = Scheduler(timer, time);
        await scheduler.StartAsync(Ct);

        await WaitForAsync(() => scheduler.NextRuns.ContainsKey("test"), "plan");
        await AdvanceUntilAsync(time, () => timer.Runs == 1, Utc(6, 1, 0, 5), "first run");
        await AdvanceUntilAsync(time, () => timer.Runs == 2, Utc(6, 1, 0, 10), "second run after a failure");
        await scheduler.StopAsync(Ct);
    }

    [Fact]
    public void Duplicate_timer_names_are_rejected() =>
        Assert.Throws<InvalidOperationException>(() =>
            new TimerScheduler([new CountingTimer("* * * * *"), new CountingTimer("* * * * *")], Berlin, new FakeTimeProvider(), NullLogger<TimerScheduler>.Instance));
}
