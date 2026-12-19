using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.LiveTv;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.LiveTv.Schedule;

/// <summary>
/// Schedule read and full replace (plan <c>m6-schedule</c> T5, acceptance "Channel API rules", "Owner's view"): field
/// paths of <c>schedule.invalid</c>, the schedule version, the source check against the owner's view with the exemption
/// of kept entries, <c>sourceForbidden</c> on read, positions of kept and changed entries, stale flag and rebuild request.
/// Both providers.
/// </summary>
public sealed class ScheduleApiTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Scene(Library Movies, Library Shows, Item Movie, Item Adult, Item Show, Item Season, FillerPreset PreRoll);

    private static async Task<Scene> SceneAsync(LiveTvApiRig rig, Guid presetOwner)
    {
        var seed = new ScheduleSeed();
        var movies = seed.Library(LibraryTypeNames.Movies);
        var shows = seed.Library(LibraryTypeNames.Shows);
        var clips = seed.Library(LibraryTypeNames.Clips);
        var movie = seed.Playable(movies, VideoKinds.Movie, "Heist", rating: 12);
        var adult = seed.Playable(movies, VideoKinds.Movie, "Night", rating: 18);
        var show = seed.Item(shows, VideoKinds.Show, "Show");
        var season = seed.Item(shows, VideoKinds.Season, "Season 1", show, 1);
        seed.Playable(shows, VideoKinds.Episode, "E1", season, 1, rating: 12);
        var preset = seed.Preset(presetOwner, clips.Id, null);
        await rig.SaveAsync(seed);
        return new Scene(movies, shows, movie, adult, show, season, preset);
    }

    private static object Entry(string sourceKind, Guid? sourceItemId = null, Guid? sourcePlaylistId = null, Guid? id = null, string order = "chronological",
        string playMode = "one", int? count = null, int? minRepeatDistance = null, string? customTitle = null) => new
        {
            id,
            sourceKind,
            sourceItemId,
            sourcePlaylistId,
            order,
            playMode,
            count,
            minRepeatDistance,
            customTitle,
            keepMultiPartTogether = false,
        };

    private static object Block(string startLocal, string[] days, object[] entries, Guid? id = null, object[]? fillers = null) => new
    {
        id,
        name = (string?)null,
        days,
        startLocal,
        entries,
        fillers = fillers ?? [],
    };

    private static object Schedule(long version, object[] blocks, object[]? fillers = null) => new { blocks, fillers = fillers ?? [], version };

    private static object Filler(string role, Guid presetId) => new { role, fillerPresetId = presetId };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Put_replaces_the_schedule_raises_the_version_marks_stale_and_requests_a_rebuild(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var scene = await SceneAsync(rig, rig.AdminId);
        var channel = await rig.CreateChannelAsync();
        rig.ClearRecorded();

        var body = Schedule(0, [
            Block("06:00", ["monday", "tuesday"], [Entry("movie", scene.Movie.Id, customTitle: "  Movie night  "), Entry("show", scene.Show.Id, playMode: "count", count: 2)],
                fillers: [Filler("preRoll", scene.PreRoll.Id)]),
            Block("18:00", ["saturday"], [Entry("season", scene.Season.Id, order: "random", minRepeatDistance: 3)]),
        ], [Filler("preRoll", scene.PreRoll.Id)]);
        var saved = await rig.ReadAsync<ScheduleView>(await rig.SendAsync(HttpMethod.Put, $"/channels/{channel.Id}/schedule", body));
        var read = await rig.ReadAsync<ScheduleView>(await rig.SendAsync(HttpMethod.Get, $"/channels/{channel.Id}/schedule"));

        Assert.Equal(1, saved.Version);
        Assert.Equal(1, read.Version);
        Assert.Equal(2, read.Blocks.Count);
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Tuesday], read.Blocks[0].Days);
        Assert.Equal(new TimeOnly(6, 0), read.Blocks[0].StartLocal);
        Assert.Equal(["Heist", "Show"], read.Blocks[0].Entries.Select(e => e.SourceTitle));
        Assert.Equal("Movie night", read.Blocks[0].Entries[0].CustomTitle);
        Assert.Equal(2, read.Blocks[0].Entries[1].Count);
        Assert.All(read.Blocks.SelectMany(b => b.Entries), e => Assert.False(e.SourceForbidden));
        Assert.Equal([new ChannelFillerView(FillerRole.PreRoll, scene.PreRoll.Id)], read.Blocks[0].Fillers);
        Assert.Equal([new ChannelFillerView(FillerRole.PreRoll, scene.PreRoll.Id)], read.Fillers);
        Assert.Equal(3, read.Blocks[1].Entries[0].MinRepeatDistance);
        var stored = await rig.ChannelAsync(channel.Id);
        Assert.True(stored.RatingStale);
        Assert.Equal(1, stored.ScheduleVersion);
        Assert.Equal(channel.Version, stored.Version);
        Assert.Equal([new ChannelScheduleRequest(channel.Id, ChannelScheduleOperation.RebuildFrom, LiveTvApiRig.Now)], rig.Requests.Requests);
        Assert.Equal([ChannelChange.Updated, ChannelChange.Removed], rig.Events.Select(e => e.Change));

        var stale = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Put, $"/channels/{channel.Id}/schedule", Schedule(0, [])));
        Assert.Equal((HttpStatusCode.Conflict, LiveTvErrors.VersionConflict, (string?)null), stale);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Invalid_schedules_answer_schedule_invalid_with_the_field_path(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var other = await rig.UserAsync();
        var scene = await SceneAsync(rig, rig.AdminId);
        var seed = new ScheduleSeed();
        var foreignPreset = seed.Preset(other, scene.Movies.Id, "ads");
        var foreignPlaylist = seed.Playlist(other, scene.Movie);
        await rig.SaveAsync(seed);
        var channel = await rig.CreateChannelAsync();
        var movie = Entry("movie", scene.Movie.Id);

        async Task<string?> FieldAsync(object schedule)
        {
            var (status, code, field) = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Put, $"/channels/{channel.Id}/schedule", schedule));
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.Equal(LiveTvErrors.ScheduleInvalid, code);
            return field;
        }

        Assert.Equal("blocks[0].entries[1].count", await FieldAsync(Schedule(0, [Block("06:00", ["monday"], [movie, Entry("movie", scene.Movie.Id, count: 2)])])));
        Assert.Equal("blocks[0].entries[0].count", await FieldAsync(Schedule(0, [Block("06:00", ["monday"], [Entry("movie", scene.Movie.Id, playMode: "count")])])));
        Assert.Equal("blocks[0].entries[0].minRepeatDistance",
            await FieldAsync(Schedule(0, [Block("06:00", ["monday"], [Entry("movie", scene.Movie.Id, order: "random", minRepeatDistance: 0)])])));
        Assert.Equal("blocks[0].entries[0].minRepeatDistance",
            await FieldAsync(Schedule(0, [Block("06:00", ["monday"], [Entry("movie", scene.Movie.Id, order: "random", minRepeatDistance: 1001)])])));
        Assert.Equal("blocks[0].entries[0].minRepeatDistance",
            await FieldAsync(Schedule(0, [Block("06:00", ["monday"], [Entry("movie", scene.Movie.Id, minRepeatDistance: 3)])])));
        Assert.Equal("blocks[1].startLocal",
            await FieldAsync(Schedule(0, [Block("06:00", ["monday", "friday"], [movie]), Block("06:00", ["sunday", "friday"], [movie])])));
        Assert.Equal("blocks[0].days", await FieldAsync(Schedule(0, [Block("06:00", [], [movie])])));
        Assert.Equal("fillers[0].role", await FieldAsync(Schedule(0, [], [Filler("tail", scene.PreRoll.Id)])));
        Assert.Equal("blocks[0].fillers[0].fillerPresetId",
            await FieldAsync(Schedule(0, [Block("06:00", ["monday"], [movie], fillers: [Filler("preRoll", foreignPreset.Id)])])));
        Assert.Equal("blocks[0].entries[0].sourcePlaylistId",
            await FieldAsync(Schedule(0, [Block("06:00", ["monday"], [Entry("playlist", sourcePlaylistId: foreignPlaylist.Id)])])));
        Assert.Equal("blocks[0].entries[0].sourceItemId", await FieldAsync(Schedule(0, [Block("06:00", ["monday"], [Entry("movie")])])));
        Assert.Equal("blocks[0].entries[0].id",
            await FieldAsync(Schedule(0, [Block("06:00", ["monday"], [Entry("movie", scene.Movie.Id, id: Guid.CreateVersion7())])])));
        Assert.Equal("blocks", await FieldAsync(Schedule(0, [.. Enumerable.Range(0, 101).Select(i => Block($"{i / 60:00}:{i % 60:00}", ["monday"], []))])));
        Assert.Equal("blocks[0].entries", await FieldAsync(Schedule(0, [Block("06:00", ["monday"], [.. Enumerable.Repeat(movie, 101)])])));
        Assert.Equal(0, (await rig.ChannelAsync(channel.Id)).ScheduleVersion);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Owner_with_max_age_12_cannot_add_an_18_movie_but_keeps_and_deletes_an_entry_it_lost(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        await rig.SetCreatorsAsync(LiveTvCreators.AdminsAndAllowed);
        var scene = await SceneAsync(rig, rig.AdminId);
        var lostLibrary = new ScheduleSeed();
        var hidden = lostLibrary.Library(LibraryTypeNames.Movies);
        var lostMovie = lostLibrary.Playable(hidden, VideoKinds.Movie, "Lost", rating: 6);
        await rig.SaveAsync(lostLibrary);
        var owner = await rig.UserAsync(maxAge: 12, canCreate: true, libraries: [scene.Movies.Id, scene.Shows.Id]);
        var channel = await rig.CreateChannelAsync(userId: owner);
        var seed = new ScheduleSeed();
        var stored = await rig.ChannelAsync(channel.Id);
        var kept = seed.Entry(stored, ScheduleSourceKind.Movie, lostMovie.Id);
        await rig.SaveAsync(seed);

        var read = await rig.ReadAsync<ScheduleView>(await rig.SendAsync(HttpMethod.Get, $"/channels/{channel.Id}/schedule", userId: owner));
        var keptView = Assert.Single(Assert.Single(read.Blocks).Entries);
        var forbidden = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Put, $"/channels/{channel.Id}/schedule",
            Schedule(read.Version, [Block("06:00", ["monday"], [Entry("movie", scene.Adult.Id)], read.Blocks[0].Id)]), owner));
        var wrongKind = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Put, $"/channels/{channel.Id}/schedule",
            Schedule(read.Version, [Block("06:00", ["monday"], [Entry("season", scene.Movie.Id)], read.Blocks[0].Id)]), owner));
        var keepIt = await rig.ReadAsync<ScheduleView>(await rig.SendAsync(HttpMethod.Put, $"/channels/{channel.Id}/schedule",
            Schedule(read.Version, [Block("06:00", ["monday"], [Entry("movie", lostMovie.Id, id: kept.Id), Entry("movie", scene.Movie.Id)], read.Blocks[0].Id)]), owner));
        var dropIt = await rig.ReadAsync<ScheduleView>(await rig.SendAsync(HttpMethod.Put, $"/channels/{channel.Id}/schedule",
            Schedule(keepIt.Version, [Block("06:00", ["monday"], [Entry("movie", scene.Movie.Id, id: keepIt.Blocks[0].Entries[1].Id)], read.Blocks[0].Id)]), owner));

        Assert.True(keptView.SourceForbidden);
        Assert.Null(keptView.SourceTitle);
        Assert.Equal((HttpStatusCode.Forbidden, LiveTvErrors.SourceForbidden, "blocks[0].entries[0].sourceItemId"), forbidden);
        Assert.Equal((HttpStatusCode.Forbidden, LiveTvErrors.SourceForbidden, "blocks[0].entries[0].sourceItemId"), wrongKind);
        Assert.Equal([true, false], keepIt.Blocks[0].Entries.Select(e => e.SourceForbidden));
        Assert.Equal(kept.Id, keepIt.Blocks[0].Entries[0].Id);
        Assert.Equal([scene.Movie.Id], dropIt.Blocks[0].Entries.Select(e => e.SourceItemId));
        var adminRead = await rig.ReadAsync<ScheduleView>(await rig.SendAsync(HttpMethod.Get, $"/channels/{channel.Id}/schedule"));
        Assert.Equal("Heist", Assert.Single(adminRead.Blocks[0].Entries).SourceTitle);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Kept_entries_keep_their_position_a_changed_source_drops_it_and_entries_may_move_between_blocks(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var scene = await SceneAsync(rig, rig.AdminId);
        var channel = await rig.CreateChannelAsync();
        var first = await rig.ReadAsync<ScheduleView>(await rig.SendAsync(HttpMethod.Put, $"/channels/{channel.Id}/schedule", Schedule(0, [
            Block("06:00", ["monday"], [Entry("movie", scene.Movie.Id), Entry("show", scene.Show.Id)]),
            Block("12:00", ["monday"], [Entry("season", scene.Season.Id)]),
        ])));
        var movieEntry = first.Blocks[0].Entries[0].Id!.Value;
        var showEntry = first.Blocks[0].Entries[1].Id!.Value;
        var seasonEntry = first.Blocks[1].Entries[0].Id!.Value;
        await using (var lease = await rig.ContextAsync())
        {
            lease.Db.SourcePositions.AddRange(new[] { movieEntry, showEntry, seasonEntry }.Select(id => new SourcePosition
            {
                EntryId = id, Round = 1, Index = 2, RoundSeed = 7, RoundStartedAt = LiveTvApiRig.Now, UpdatedAt = LiveTvApiRig.Now,
            }));
            await lease.Db.SaveChangesAsync(Ct);
        }

        var second = await rig.ReadAsync<ScheduleView>(await rig.SendAsync(HttpMethod.Put, $"/channels/{channel.Id}/schedule", Schedule(first.Version, [
            Block("12:00", ["monday"], [Entry("show", scene.Show.Id, id: showEntry), Entry("season", scene.Season.Id, id: seasonEntry)], first.Blocks[1].Id),
            Block("20:00", ["monday"], [Entry("movie", scene.Adult.Id, id: movieEntry)]),
        ])));

        Assert.Equal([first.Blocks[1].Id], second.Blocks.Take(1).Select(b => b.Id));
        Assert.NotEqual(first.Blocks[0].Id, second.Blocks[1].Id);
        Assert.Equal([showEntry, seasonEntry], second.Blocks[0].Entries.Select(e => e.Id!.Value));
        Assert.Equal(movieEntry, second.Blocks[1].Entries[0].Id);
        await using var check = await rig.ContextAsync();
        Assert.Equal(new[] { seasonEntry, showEntry }.Order(), await check.Db.SourcePositions.Select(p => p.EntryId).OrderBy(id => id).ToListAsync(Ct));
        Assert.False(await check.Db.ScheduleBlocks.AnyAsync(b => b.Id == first.Blocks[0].Id, Ct));
        var indexes = await check.Db.ScheduleEntries.Where(e => e.BlockId == first.Blocks[1].Id).OrderBy(e => e.Index)
            .Select(e => new { e.Id, e.Index }).ToListAsync(Ct);
        Assert.Equal(new[] { (showEntry, 0), (seasonEntry, 1) }, indexes.Select(i => (i.Id, i.Index)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Previous_owners_playlist_and_preset_stay_after_a_transfer_marked_forbidden_and_can_be_deleted(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var scene = await SceneAsync(rig, rig.AdminId);
        var seed = new ScheduleSeed();
        var playlist = seed.Playlist(rig.AdminId, scene.Movie);
        await rig.SaveAsync(seed);
        var newOwner = await rig.UserAsync(libraries: [scene.Movies.Id]);
        var channel = await rig.CreateChannelAsync();
        var saved = await rig.ReadAsync<ScheduleView>(await rig.SendAsync(HttpMethod.Put, $"/channels/{channel.Id}/schedule", Schedule(0,
            [Block("06:00", ["monday"], [Entry("playlist", sourcePlaylistId: playlist.Id)])], [Filler("preRoll", scene.PreRoll.Id)])));
        var current = await rig.ReadAsync<ChannelView>(await rig.SendAsync(HttpMethod.Get, $"/channels/{channel.Id}"));
        await rig.ReadAsync<ChannelView>(await rig.SendAsync(HttpMethod.Patch, $"/channels/{channel.Id}", new { version = current.Version, ownerUserId = newOwner }));

        var read = await rig.ReadAsync<ScheduleView>(await rig.SendAsync(HttpMethod.Get, $"/channels/{channel.Id}/schedule", userId: newOwner));
        var entry = Assert.Single(read.Blocks[0].Entries);
        var keep = await rig.ReadAsync<ScheduleView>(await rig.SendAsync(HttpMethod.Put, $"/channels/{channel.Id}/schedule", Schedule(read.Version,
            [Block("06:00", ["monday"], [Entry("playlist", sourcePlaylistId: playlist.Id, id: entry.Id)], read.Blocks[0].Id)],
            [Filler("preRoll", scene.PreRoll.Id)]), newOwner));
        var readd = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Put, $"/channels/{channel.Id}/schedule", Schedule(keep.Version,
            [Block("06:00", ["monday"], [Entry("playlist", sourcePlaylistId: playlist.Id)], read.Blocks[0].Id)]), newOwner));
        var cleared = await rig.ReadAsync<ScheduleView>(await rig.SendAsync(HttpMethod.Put, $"/channels/{channel.Id}/schedule", Schedule(keep.Version, []), newOwner));

        Assert.Equal(1, saved.Version);
        Assert.True(entry.SourceForbidden);
        Assert.Equal(playlist.Name, entry.SourceTitle);
        Assert.Equal([new ChannelFillerView(FillerRole.PreRoll, scene.PreRoll.Id)], keep.Fillers);
        Assert.Equal((HttpStatusCode.BadRequest, LiveTvErrors.ScheduleInvalid, "blocks[0].entries[0].sourcePlaylistId"), readd);
        Assert.Empty(cleared.Blocks);
        Assert.Empty(cleared.Fillers);
    }
}
