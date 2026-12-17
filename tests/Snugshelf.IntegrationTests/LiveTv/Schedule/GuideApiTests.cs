using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.LiveTv;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Streaming.LiveTv.Schedule.Api;

namespace Snugshelf.IntegrationTests.LiveTv.Schedule;

/// <summary>
/// The read side (plan <c>m6-schedule</c> T5, acceptance "now" and guide folding) on programs inserted directly: the guide
/// window and its folding by <c>GroupId</c> (including a padding-only group folded to <c>Fallback</c>), the channel list
/// with folded now and next, and <c>now</c> with its query budget, its 503 and when it requests <c>Extend</c>. Both providers.
/// </summary>
public sealed class GuideApiTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset T = LiveTvApiRig.Now;

    private sealed record Scene(Snugshelf.Core.Entities.Channel Channel, Snugshelf.Core.Entities.Channel Empty, Item Movie, Item Late,
        Dictionary<string, ChannelProgram> Programs);

    /// <summary>
    /// Group 1 (10:00 to 11:00): ident, pre-roll, content to 20 min, mid-roll, content 20 to 40 min, post-roll, tail.
    /// Group 2 (11:00 to 12:00): two item-less fallbacks. Group 3 (12:00 to 13:00): one content program.
    /// </summary>
    private static async Task<Scene> SceneAsync(LiveTvApiRig rig)
    {
        var seed = new ScheduleSeed();
        var movies = seed.Library(LibraryTypeNames.Movies);
        var clips = seed.Library(LibraryTypeNames.Clips);
        var movie = seed.Playable(movies, VideoKinds.Movie, "Heist");
        var late = seed.Playable(movies, VideoKinds.Movie, "Late");
        var clip = seed.Playable(clips, VideoKinds.Clip, "Clip");
        var channel = seed.Channel(rig.AdminId, 2);
        var empty = seed.Channel(rig.AdminId, 1);
        await rig.SaveAsync(seed);

        var programs = new Dictionary<string, ChannelProgram>
        {
            ["ident"] = Program(channel, 1, ProgramRole.Ident, T, T.AddSeconds(10), clip.Id, "Clip"),
            ["pre"] = Program(channel, 1, ProgramRole.PreRoll, T.AddSeconds(10), T.AddSeconds(40), clip.Id, "Clip"),
            ["content1"] = Program(channel, 1, ProgramRole.Content, T.AddSeconds(40), T.AddSeconds(40).AddMinutes(20), movie.Id, "Movie night", 0,
                TimeSpan.FromMinutes(20).Ticks),
            ["mid"] = Program(channel, 1, ProgramRole.MidRoll, T.AddSeconds(40).AddMinutes(20), T.AddSeconds(100).AddMinutes(20), clip.Id, "Clip"),
            ["content2"] = Program(channel, 1, ProgramRole.Content, T.AddSeconds(100).AddMinutes(20), T.AddSeconds(100).AddMinutes(40), movie.Id,
                "Movie night", TimeSpan.FromMinutes(20).Ticks, TimeSpan.FromMinutes(40).Ticks),
            ["post"] = Program(channel, 1, ProgramRole.PostRoll, T.AddSeconds(100).AddMinutes(40), T.AddMinutes(42), clip.Id, "Clip"),
            ["tail"] = Program(channel, 1, ProgramRole.Tail, T.AddMinutes(42), T.AddHours(1), clip.Id, "Clip"),
            ["fallback1"] = Program(channel, 2, ProgramRole.Fallback, T.AddHours(1), T.AddMinutes(90), null, ""),
            ["fallback2"] = Program(channel, 2, ProgramRole.Fallback, T.AddMinutes(90), T.AddHours(2), null, ""),
            ["late"] = Program(channel, 3, ProgramRole.Content, T.AddHours(2), T.AddHours(3), late.Id, "Late", 0, TimeSpan.FromHours(1).Ticks),
        };
        await using var lease = await rig.ContextAsync();
        foreach (var program in programs.Values)
        {
            lease.Db.ChannelPrograms.Add(program);
            await lease.Db.SaveChangesAsync(Ct);
        }
        return new Scene(channel, empty, movie, late, programs);
    }

    private static ChannelProgram Program(Snugshelf.Core.Entities.Channel channel, long group, ProgramRole role, DateTimeOffset start, DateTimeOffset end,
        Guid? itemId, string title, long inTicks = 0, long outTicks = 0) => new()
        {
            ChannelId = channel.Id, GroupId = group, Role = role, StartsAt = start, EndsAt = end, ItemId = itemId, Title = title,
            InPointTicks = inTicks, OutPointTicks = outTicks == 0 && itemId is not null ? (end - start).Ticks : outTicks,
        };

    private static string Iso(DateTimeOffset value) => Uri.EscapeDataString(value.ToString("O"));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Guide_folds_groups_overlapping_the_window_and_refuses_bad_windows(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var scene = await SceneAsync(rig);
        var p = scene.Programs;

        var guide = await rig.ReadAsync<List<GuideChannel>>(await rig.SendAsync(HttpMethod.Get, $"/guide?from={Iso(T.AddMinutes(30))}&to={Iso(T.AddMinutes(75))}"));
        var only = await rig.ReadAsync<List<GuideChannel>>(await rig.SendAsync(HttpMethod.Get,
            $"/guide?from={Iso(T.AddHours(2))}&to={Iso(T.AddHours(4))}&channelIds={scene.Channel.Id}"));
        var tooLong = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Get, $"/guide?from={Iso(T)}&to={Iso(T.AddHours(24).AddSeconds(1))}"));
        var reversed = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Get, $"/guide?from={Iso(T.AddHours(1))}&to={Iso(T)}"));
        var full = await rig.SendAsync(HttpMethod.Get, $"/guide?from={Iso(T)}&to={Iso(T.AddHours(24))}");

        Assert.Equal([scene.Empty.Id, scene.Channel.Id], guide.Select(g => g.Id));
        Assert.Empty(guide[0].Programs);
        Assert.Equal(new[]
        {
            new ProgramView(p["content1"].Id, scene.Movie.Id, "Movie night", ProgramRole.Content, T, T.AddHours(1), 0, 2_400_000),
            new ProgramView(p["fallback1"].Id, null, "", ProgramRole.Fallback, T.AddHours(1), T.AddHours(2), 0, 0),
        }, guide[1].Programs);
        var lateOnly = Assert.Single(only);
        Assert.Equal([new ProgramView(p["late"].Id, scene.Late.Id, "Late", ProgramRole.Content, T.AddHours(2), T.AddHours(3), 0, 3_600_000)], lateOnly.Programs);
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "to"), tooLong);
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "to"), reversed);
        Assert.Equal(HttpStatusCode.OK, full.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Channel_list_shows_the_folded_now_and_next_groups_by_number(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var scene = await SceneAsync(rig);
        rig.Clock.Advance(TimeSpan.FromMinutes(30));

        var list = await rig.ReadAsync<List<ChannelSummary>>(await rig.SendAsync(HttpMethod.Get, "/channels"));

        Assert.Equal([1, 2], list.Select(c => c.Number));
        Assert.Null(list[0].Now);
        Assert.Null(list[0].Next);
        Assert.Equal(new ProgramView(scene.Programs["content1"].Id, scene.Movie.Id, "Movie night", ProgramRole.Content, T, T.AddHours(1), 0, 2_400_000),
            list[1].Now);
        Assert.Equal(new ProgramView(scene.Programs["fallback1"].Id, null, "", ProgramRole.Fallback, T.AddHours(1), T.AddHours(2), 0, 0), list[1].Next);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Now_reads_the_row_at_the_point_and_the_next_row_in_three_queries_without_a_request(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var scene = await SceneAsync(rig);
        var p = scene.Programs;

        var now = await rig.ReadAsync<NowView>(await rig.SendAsync(HttpMethod.Get, $"/channels/{scene.Channel.Id}/now?at={Iso(T.AddMinutes(25))}"));

        Assert.Equal(T, now.ServerTime);
        Assert.Equal(new ProgramView(p["content2"].Id, scene.Movie.Id, "Movie night", ProgramRole.Content, p["content2"].StartsAt, p["content2"].EndsAt,
            1_200_000, 2_400_000), now.Program);
        Assert.Equal((long)(T.AddMinutes(25) - p["content2"].StartsAt).TotalMilliseconds, now.OffsetMs);
        Assert.Equal(p["post"].Id, now.Next!.Id);
        Assert.Equal(ProgramRole.PostRoll, now.Next.Role);
        Assert.Empty(rig.Requests.Requests);

        var counter = new ScheduleQueryCounter();
        var service = ActivatorUtilities.CreateInstance<LiveTvChannelService>(rig.Host.Host.Services, counter.Contexts(rig.Host.Db));
        var cache = rig.Service<IItemVisibilityCache>();
        var viewerId = await rig.UserAsync();
        Assert.NotNull(await cache.GetViewerAsync(viewerId, Ct));
        LiveTvResult<NowView>? counted = null;
        var queries = await counter.CountAsync(async () =>
        {
            var viewer = await cache.GetViewerAsync(viewerId, Ct);
            counted = await service.NowAsync(viewer!, scene.Channel.Id, T.AddMinutes(25), Ct);
        });
        Assert.Equal(3, queries);
        Assert.Equal(now.Program, counted!.Value!.Program);
        Assert.Empty(rig.Requests.Requests);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Now_without_a_row_answers_503_and_requests_extend_only_inside_the_horizon(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var scene = await SceneAsync(rig);

        var inside = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Get, $"/channels/{scene.Channel.Id}/now?at={Iso(T.AddHours(5))}"));
        var requestsInside = rig.Requests.Requests.ToList();
        rig.ClearRecorded();
        var beyond = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Get, $"/channels/{scene.Channel.Id}/now?at={Iso(T.AddHours(48).AddSeconds(1))}"));
        var past = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Get, $"/channels/{scene.Channel.Id}/now?at={Iso(T.AddHours(-1))}"));
        var empty = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Get, $"/channels/{scene.Empty.Id}/now"));

        Assert.Equal((HttpStatusCode.ServiceUnavailable, LiveTvErrors.SchedulePending, (string?)null), inside);
        Assert.Equal([new ChannelScheduleRequest(scene.Channel.Id, ChannelScheduleOperation.Extend)], requestsInside);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, LiveTvErrors.SchedulePending, (string?)null), beyond);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, LiveTvErrors.SchedulePending, (string?)null), past);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, LiveTvErrors.SchedulePending, (string?)null), empty);
        Assert.Equal([new ChannelScheduleRequest(scene.Empty.Id, ChannelScheduleOperation.Extend)], rig.Requests.Requests);
    }
}
