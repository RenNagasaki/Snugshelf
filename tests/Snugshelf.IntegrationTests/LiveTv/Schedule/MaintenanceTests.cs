using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.Lifecycle;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Streaming.LiveTv.Schedule.Api;
using Snugshelf.Streaming.LiveTv.Schedule.Maintenance;

namespace Snugshelf.IntegrationTests.LiveTv.Schedule;

/// <summary>
/// The <c>housekeeping</c> steps of plan <c>m6-schedule</c> T6: <c>channel-programs</c> (8 days, random history kept,
/// batches) and <c>channel-logos</c> (orphans older than 1 hour, deleted after the commit). Both providers.
/// </summary>
public sealed class MaintenanceTests(PostgresFixture postgres)
{
    // A Monday at the start of the channel's only block (Monday 06:00 UTC, ScheduleSeed.Entry).
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 6, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static T Step<T>(ItemHost host) where T : IHousekeepingStep =>
        host.Host.Services.GetServices<IHousekeepingStep>().OfType<T>().Single();

    private static ChannelProgram Program(Channel channel, DateTimeOffset start, DateTimeOffset end, ScheduleEntry? entry = null,
        ProgramRole role = ProgramRole.Content, long? group = null) =>
        new()
        {
            ChannelId = channel.Id, StartsAt = start, EndsAt = end, Role = role, EntryId = entry?.Id, GroupId = group ?? start.ToUnixTimeSeconds(),
            Title = string.Create(CultureInfo.InvariantCulture, $"{role} {start:yyyy-MM-dd HH:mm:ss}"),
        };

    private static async Task<HousekeepingStepResult> RunProgramsAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        return await Step<ChannelProgramRetentionStep>(host).RunAsync(db, new HousekeepingContext(Now), Ct);
    }

    private static async Task<List<string>> TitlesAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        return await db.ChannelPrograms.AsNoTracking().OrderBy(p => p.StartsAt).Select(p => p.Title).ToListAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Programs_ending_more_than_8_days_ago_go_and_the_last_weekly_occurrence_stays(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var seed = new ScheduleSeed();
        var movies = seed.Library(LibraryTypeNames.Movies);
        var movie = seed.Playable(movies, VideoKinds.Movie, "Movie");
        var channel = seed.Channel(host.AdminId, 1);
        var entry = seed.Entry(channel, ScheduleSourceKind.Movie, movie.Id);
        var cutoff = Now - TimeSpan.FromDays(8);
        var second = TimeSpan.FromSeconds(1);
        await using (var db = await host.ContextAsync())
        {
            await seed.SaveAsync(db);
            db.ChannelPrograms.AddRange(
                Program(channel, cutoff - TimeSpan.FromHours(1), cutoff - second, entry),
                Program(channel, cutoff - second, cutoff, entry, ProgramRole.Tail),
                Program(channel, cutoff, cutoff + second, entry, ProgramRole.Fallback),
                Program(channel, new(2026, 11, 23, 6, 0, 0, TimeSpan.Zero), new(2026, 11, 23, 8, 0, 0, TimeSpan.Zero), entry),
                Program(channel, new(2026, 11, 30, 6, 0, 0, TimeSpan.Zero), new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero), entry),
                Program(channel, new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero), Now, null, ProgramRole.Fallback),
                Program(channel, Now, Now + TimeSpan.FromHours(2), entry));
            await db.SaveChangesAsync(Ct);
        }

        var result = await RunProgramsAsync(host);

        Assert.Equal(2, result.Deleted);
        Assert.False(result.More);
        Assert.Null(result.AfterCommit);
        Assert.Equal(
        [
            "Tail 2026-11-29 05:59:59", "Fallback 2026-11-29 06:00:00", "Content 2026-11-30 06:00:00", "Fallback 2026-11-30 08:00:00",
            "Content 2026-12-07 06:00:00",
        ], await TitlesAsync(host));
        Assert.Equal(0, (await RunProgramsAsync(host)).Deleted);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Random_entries_keep_every_program_of_their_newest_min_repeat_distance_groups_started_by_now(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var seed = new ScheduleSeed();
        var movies = seed.Library(LibraryTypeNames.Movies);
        var movie = seed.Playable(movies, VideoKinds.Movie, "Movie");
        var channel = seed.Channel(host.AdminId, 1);
        var onlyOld = seed.Entry(channel, ScheduleSourceKind.Movie, movie.Id);
        var mixed = seed.Entry(channel, ScheduleSourceKind.Movie, movie.Id);
        var chronological = seed.Entry(channel, ScheduleSourceKind.Movie, movie.Id);
        foreach (var random in new[] { onlyOld, mixed })
        {
            random.Order = ScheduleOrder.Random;
            random.MinRepeatDistance = 3;
        }
        var minute = TimeSpan.FromMinutes(1);
        DateTimeOffset Day(int offset) => Now + TimeSpan.FromDays(offset);
        await using (var db = await host.ContextAsync())
        {
            await seed.SaveAsync(db);
            // Mid-rolls split each item into two content programs: keeping 3 content programs would cut the third group.
            foreach (var day in new[] { -20, -19, -18, -17, -16 })
            {
                var start = Day(day);
                var group = 100 + day;
                db.ChannelPrograms.AddRange(
                    Program(channel, start - 10 * minute, start, onlyOld, ProgramRole.PreRoll, group),
                    Program(channel, start, start + 20 * minute, onlyOld, ProgramRole.Content, group),
                    Program(channel, start + 20 * minute, start + 22 * minute, onlyOld, ProgramRole.MidRoll, group),
                    Program(channel, start + 22 * minute, start + 50 * minute, onlyOld, ProgramRole.Content, group));
            }
            foreach (var day in new[] { -15, -14, -2, -1 })
                db.ChannelPrograms.Add(Program(channel, Day(day), Day(day) + 60 * minute, mixed, group: 100 + day));
            db.ChannelPrograms.Add(Program(channel, Now + 60 * minute, Now + 120 * minute, mixed, group: 101));
            db.ChannelPrograms.Add(Program(channel, Day(-13), Day(-13) + 60 * minute, chronological, group: 87));
            await db.SaveChangesAsync(Ct);
        }

        var result = await RunProgramsAsync(host);

        Assert.Equal(10, result.Deleted);
        Assert.False(result.More);
        await using var check = await host.ContextAsync();
        var kept = await check.ChannelPrograms.AsNoTracking().OrderBy(p => p.StartsAt)
            .Select(p => new { p.EntryId, p.GroupId, p.Role }).ToListAsync(Ct);
        var oldKept = kept.Where(p => p.EntryId == onlyOld.Id).ToList();
        Assert.Equal(12, oldKept.Count);
        Assert.Equal([82L, 83L, 84L], oldKept.Select(p => p.GroupId).Distinct());
        Assert.Equal(
            [ProgramRole.PreRoll, ProgramRole.Content, ProgramRole.MidRoll, ProgramRole.Content],
            oldKept.Where(p => p.GroupId == 82).Select(p => p.Role));
        Assert.Equal([86L, 98L, 99L, 101L], kept.Where(p => p.EntryId == mixed.Id).Select(p => p.GroupId));
        Assert.DoesNotContain(kept, p => p.EntryId == chronological.Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deletes_in_batches_across_both_phases_and_reports_more(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton(new HousekeepingOptions { BatchSize = 3 }));
        var seed = new ScheduleSeed();
        var movies = seed.Library(LibraryTypeNames.Movies);
        var movie = seed.Playable(movies, VideoKinds.Movie, "Movie");
        var channel = seed.Channel(host.AdminId, 1);
        var random = seed.Entry(channel, ScheduleSourceKind.Movie, movie.Id);
        random.Order = ScheduleOrder.Random;
        random.MinRepeatDistance = 1;
        var hour = TimeSpan.FromHours(1);
        await using (var db = await host.ContextAsync())
        {
            await seed.SaveAsync(db);
            foreach (var day in new[] { 30, 29 })
                db.ChannelPrograms.Add(Program(channel, Now - TimeSpan.FromDays(day), Now - TimeSpan.FromDays(day) + hour, null, ProgramRole.Fallback));
            foreach (var day in new[] { 20, 19, 18, 17 })
                db.ChannelPrograms.Add(Program(channel, Now - TimeSpan.FromDays(day), Now - TimeSpan.FromDays(day) + hour, random));
            await db.SaveChangesAsync(Ct);
        }

        var first = await RunProgramsAsync(host);
        var second = await RunProgramsAsync(host);
        var third = await RunProgramsAsync(host);

        Assert.Equal((3, true), (first.Deleted, first.More));
        Assert.Equal((2, false), (second.Deleted, second.More));
        Assert.Equal((0, false), (third.Deleted, third.More));
        Assert.Equal(["Content 2026-11-20 06:00:00"], await TitlesAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Logo_files_without_a_matching_channel_go_after_the_commit_once_older_than_an_hour(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var seed = new ScheduleSeed();
        var withLogo = seed.Channel(host.AdminId, 1);
        withLogo.LogoHash = "abc123";
        var withoutLogo = seed.Channel(host.AdminId, 2);
        await using (var db = await host.ContextAsync())
            await seed.SaveAsync(db);
        var step = Step<ChannelLogoStep>(host);
        var logos = host.Host.Services.GetRequiredService<ChannelLogoFiles>();
        var root = logos.Root;

        await using (var db = await host.ContextAsync())
            Assert.Equal(0, (await step.RunAsync(db, new HousekeepingContext(Now), Ct)).Deleted);

        Directory.CreateDirectory(root);
        var stranger = Guid.CreateVersion7();
        var files = new Dictionary<string, TimeSpan>
        {
            [$"{withLogo.Id:D}-abc123.png"] = TimeSpan.FromHours(2),
            [$"{withLogo.Id:D}-old999.png"] = TimeSpan.FromHours(2),
            [Path.GetFileName(logos.NewTempPath(withLogo.Id, "abc123", "png"))] = TimeSpan.FromHours(2),
            [$"{withoutLogo.Id:D}-abc123.webp"] = TimeSpan.FromHours(2),
            [$"{stranger:D}-def456.webp"] = TimeSpan.FromMinutes(61),
            [$"{stranger:D}-fresh.png"] = TimeSpan.FromMinutes(59),
            ["upload.tmp"] = TimeSpan.FromHours(2),
            ["fresh.tmp"] = TimeSpan.FromMinutes(10),
        };
        foreach (var (name, age) in files)
        {
            var path = Path.Combine(root, name);
            await File.WriteAllBytesAsync(path, [1], Ct);
            File.SetLastWriteTimeUtc(path, (Now - age).UtcDateTime);
        }

        HousekeepingStepResult result;
        await using (var db = await host.ContextAsync())
            result = await step.RunAsync(db, new HousekeepingContext(Now), Ct);

        Assert.Equal(5, result.Deleted);
        Assert.False(result.More);
        Assert.Equal(files.Count, Directory.GetFiles(root).Length);
        Assert.NotNull(result.AfterCommit);
        result.AfterCommit.Committed();
        Assert.Equal(new[] { $"{withLogo.Id:D}-abc123.png", $"{stranger:D}-fresh.png", "fresh.tmp" }.Order(StringComparer.Ordinal),
            Directory.GetFiles(root).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }
}
