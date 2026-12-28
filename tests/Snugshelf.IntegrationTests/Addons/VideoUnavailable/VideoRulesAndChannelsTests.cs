using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Data.Cleanup;
using Snugshelf.IntegrationTests.Cleanup.Rules;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Kinds;
using Snugshelf.IntegrationTests.LiveTv.Schedule;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Streaming.LiveTv.Schedule;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Addons.VideoUnavailable;

/// <summary>
/// ADDONS.md 9.2, rows "Deletion rules on such libraries" and "Live TV fillers", with the bundled <c>snugshelf.video</c>
/// disabled before the start. Both providers.
/// </summary>
public sealed class VideoRulesAndChannelsTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Start = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Armed_rules_on_video_libraries_go_to_dry_run_with_a_notice_each_and_other_rules_stay_armed(DatabaseKind kind)
    {
        var (first, scene) = await VideoScene.StartAsync(kind, postgres);
        var movies = await ArmedAsync(first, "Old movies", CleanupScope.Movie, scene.Movies);
        var shows = await ArmedAsync(first, "Old episodes", CleanupScope.Episode, scene.Shows);
        var mixed = await ArmedAsync(first, "Old anything", CleanupScope.Movie, scene.Films, scene.Movies);
        var films = await ArmedAsync(first, "Old films", CleanupScope.Movie, scene.Films);

        await using var host = await first.RestartWithVideoAsync(false, VideoScene.Services);

        var rules = (await host.ReadAsync<List<CleanupRuleView>>(await host.SendJsonAsync(HttpMethod.Get, "/cleanup/rules")))
            .ToDictionary(r => r.Id, r => (r.DryRun, r.DryRunReason));
        foreach (var rule in new[] { movies, shows, mixed })
            Assert.Equal((true, "cleanup.rule.library_type_unavailable"), rules[rule]);
        Assert.Equal((false, null), rules[films]);
        Assert.Equal(new[] { movies, shows, mixed }.Select(CleanupRuleTransitions.NoticeScope).Order(StringComparer.Ordinal),
            (await host.NoticesAsync("cleanup.rule.library_type_unavailable")).Select(n => n.Scope).Order(StringComparer.Ordinal));
    }

    private static async Task<Guid> ArmedAsync(ItemHost host, string name, CleanupScope scope, params Guid[] libraries)
    {
        var rule = await host.CreateRuleAsync(new CleanupRuleInput(Name: name, Scope: scope, Action: CleanupAction.MoveToTrash, LibraryIds: libraries,
            Conditions: And(AddedOver(30))));
        var armed = await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/arm"));
        Assert.False(armed.DryRun);
        return rule.Id;
    }

    /// <summary>A preset drawing from the clips library loses its fillers, and the channel's notice says why.</summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_channel_with_a_clips_library_as_filler_schedules_only_its_content_and_an_admin_notice_names_it(DatabaseKind kind)
    {
        var (channel, notices) = await RunWithoutFillersAsync(kind, presetNamesLibrary: true);

        var notice = Assert.Single(notices);
        Assert.Equal(
            (channel.Id.ToString("D"), AdminNoticeSeverity.Warning,
                $"Channel '{channel.Name}' plays no fillers: its filler libraries have the unavailable library type clips (addon disabled or missing)."),
            (notice.Scope, notice.Severity, notice.Message));
    }

    /// <summary>A preset may name only a clip tag; without the addon no kind is filler-capable, so its channel loses every filler too.</summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_channel_whose_filler_preset_names_only_a_tag_schedules_only_its_content_and_an_admin_notice_names_it(DatabaseKind kind)
    {
        var (channel, notices) = await RunWithoutFillersAsync(kind, presetNamesLibrary: false);

        var notice = Assert.Single(notices);
        Assert.Equal(
            (channel.Id.ToString("D"), AdminNoticeSeverity.Warning,
                $"Channel '{channel.Name}' plays no fillers: no available library type has clips for its presets by clip tag (addon disabled or missing)."),
            (notice.Scope, notice.Severity, notice.Message));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_channel_mixing_a_clips_library_and_a_tag_gets_one_notice_and_one_with_an_available_library_gets_none(DatabaseKind kind)
    {
        static void Services(IServiceCollection s)
        {
            foreach (var type in TestLibraryTypes.Types.Where(t => t.Name == TestLibraryTypes.Films))
                s.AddSingleton(type);
        }

        var first = await VideoSwitch.StartAsync(kind, postgres, Services);
        var scene = new ScheduleScene();
        var clips = scene.Library(VideoTypeNames.Clips);
        var films = scene.Library(TestLibraryTypes.Films);
        var mixed = scene.Channel(first.AdminId, Start);
        var available = scene.Channel(first.AdminId, Start);
        foreach (var (channel, role, library) in new (Channel, FillerRole, Library?)[]
            { (mixed, FillerRole.PreRoll, clips), (mixed, FillerRole.Tail, null), (available, FillerRole.PreRoll, films), (available, FillerRole.Tail, null) })
        {
            var preset = scene.Preset(first.AdminId, role, "ads");
            preset.ClipLibraryId = library?.Id;
            scene.Filler(channel, preset);
        }
        await using (var db = await first.ContextAsync())
            await scene.SaveAsync(db);

        await using var host = await first.RestartWithVideoAsync(false, Services);

        var notice = Assert.Single(await host.NoticesAsync("livetv.fillers_unavailable"));
        Assert.Equal(
            (mixed.Id.ToString("D"),
                $"Channel '{mixed.Name}' plays no fillers: its filler libraries have the unavailable library type clips, "
                + "no available library type has clips for its presets by clip tag (addon disabled or missing)."),
            (notice.Scope, notice.Message));
    }

    /// <summary>
    /// A channel of one film with the clip "Ad" as pre-roll: scheduled with the addon, then a second one like it without
    /// (<c>testfilms</c> stays available), whose filler notices are returned.
    /// </summary>
    private async Task<(Channel Channel, List<AdminNotice> Notices)> RunWithoutFillersAsync(DatabaseKind kind, bool presetNamesLibrary)
    {
        static void Services(IServiceCollection s)
        {
            foreach (var type in TestLibraryTypes.Types.Where(t => t.Name == TestLibraryTypes.Films))
                s.AddSingleton(type);
            s.AddSingleton<TimeProvider>(new ManualClock(Start));
            s.AddSingleton<IChannelScheduleRequests>(new LiveTvApiRig.RecordingRequests());
        }

        var first = await VideoSwitch.StartAsync(kind, postgres, Services);
        var scene = new ScheduleScene();
        var film = scene.Seed.Item(scene.Library(TestLibraryTypes.Films), TestLibraryTypes.Film, "Arrival", createdAt: ScheduleScene.Early);
        scene.Seed.Version(film, ScheduleScene.Ms(50));
        var clips = scene.Library(VideoTypeNames.Clips);
        var ad = scene.Clip(clips, "Ad", 30_000, null, "ads");
        var before = Channel(scene, first.AdminId, film, presetNamesLibrary ? clips : null);
        var after = Channel(scene, first.AdminId, film, presetNamesLibrary ? clips : null);
        await using (var db = await first.ContextAsync())
            await scene.SaveAsync(db);
        Assert.Equal(
            [
                (Start, ProgramRole.PreRoll, (Guid?)ad.Id), (Start.AddSeconds(30), ProgramRole.Content, film.Id),
                (Start.AddSeconds(3030), ProgramRole.PreRoll, ad.Id), (Start.AddSeconds(3060), ProgramRole.Content, film.Id),
                (Start.AddSeconds(6060), ProgramRole.PreRoll, ad.Id), (Start.AddSeconds(6090), ProgramRole.Content, film.Id),
            ],
            await ScheduledAsync(first, before.Id));

        await using var host = await first.RestartWithVideoAsync(false, Services);
        Assert.Equal(
            [
                (Start, ProgramRole.Content, (Guid?)film.Id), (Start.AddMinutes(50), ProgramRole.Content, film.Id),
                (Start.AddMinutes(100), ProgramRole.Content, film.Id),
            ],
            await ScheduledAsync(host, after.Id));
        return (after, [.. (await host.NoticesAsync("livetv.fillers_unavailable")).Where(n => n.Scope != before.Id.ToString("D"))]);
    }

    private static Channel Channel(ScheduleScene scene, Guid owner, Item content, Library? clips)
    {
        var channel = scene.Channel(owner, Start);
        scene.Entry(scene.Block(channel, ScheduleScene.EveryDay, 0), ScheduleSourceKind.Movie, content.Id);
        var preset = scene.Preset(owner, FillerRole.PreRoll, "ads");
        preset.ClipLibraryId = clips?.Id;
        scene.Filler(channel, preset);
        return channel;
    }

    private static async Task<List<(DateTimeOffset StartsAt, ProgramRole Role, Guid? ItemId)>> ScheduledAsync(ItemHost host, Guid channelId)
    {
        host.Host.Services.GetRequiredService<SnugshelfSettings>().LiveTv.HorizonHours = 2;
        await host.Host.Services.GetRequiredService<ChannelScheduleBuilder>().RunAsync(channelId, ChannelScheduleOperation.Extend, null, Ct);
        await using var db = await host.ContextAsync();
        var programs = await db.ChannelPrograms.AsNoTracking().Where(p => p.ChannelId == channelId).ToListAsync(Ct);
        return [.. programs.Select(ProgramRow.Of).OrderBy(p => p.StartsAt).Select(p => (p.StartsAt, p.Role, p.ItemId))];
    }
}
