using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.LiveTv;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.LiveTv.Schedule;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.LiveTv.AudioPins;

/// <summary>
/// The audio pin routes (D143, work package Scope 4, acceptance "API"): exact bodies, idempotent PUT, the limit, hidden
/// items, refusals, the channel event and the cascade of a channel deletion. Both providers.
/// </summary>
public sealed class AudioPinApiTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// "Two Dubs" (1080p: 1 ger Kinofassung 6ch default, 2 ger Comedy 2ch, 3 eng 6ch; 720p: 1 ger Kinofassung, 2 eng 6ch),
    /// an episode "Show - S01E02 - Pilot", a clip, a silent movie, a removed movie and the show itself, plus channel 1 of
    /// the admin.
    /// </summary>
    private sealed record Scene(Guid Movies, Guid Clips, Item TwoDubs, MediaVersion Hd, MediaVersion Sd, Item Episode, Item Show, Item Clip,
        Item Silent, Item Removed, Channel Channel);

    private static Scene Seed(ScheduleSeed seed, Guid ownerId)
    {
        var movies = seed.Library(LibraryTypeNames.Movies);
        var shows = seed.Library(LibraryTypeNames.Shows);
        var clips = seed.Library(LibraryTypeNames.Clips);
        var twoDubs = seed.Item(movies, VideoKinds.Movie, "Two Dubs");
        var hd = seed.Version(twoDubs, height: 1080);
        seed.Audio(hd, 1, "ger", "Kinofassung", 6, isDefault: true, codec: "ac3");
        seed.Audio(hd, 2, "ger", "Comedy", 2);
        seed.Audio(hd, 3, "eng", null, 6, codec: "eac3");
        var sd = seed.Version(twoDubs, height: 720);
        seed.Audio(sd, 1, "ger", "Kinofassung", 6, isDefault: true, codec: "ac3");
        seed.Audio(sd, 2, "eng", null, 6, codec: "eac3");
        var show = seed.Item(shows, VideoKinds.Show, "Show");
        var season = seed.Item(shows, VideoKinds.Season, "Season 1", show, index: 1);
        var episode = seed.Item(shows, VideoKinds.Episode, "Pilot", season, index: 2);
        seed.Audio(seed.Version(episode), 1, "eng", null, 2, isDefault: true);
        var clip = seed.Item(clips, VideoKinds.Clip, "Ident");
        seed.Audio(seed.Version(clip), 1, null, null, 2);
        var silent = seed.Item(movies, VideoKinds.Movie, "Silent");
        seed.Version(silent);
        var removed = seed.Item(movies, VideoKinds.Movie, "Gone", removedAt: ScheduleSeed.T0);
        seed.Audio(seed.Version(removed), 1, "ger", null, 2);
        var channel = seed.Channel(ownerId, 1);
        return new Scene(movies.Id, clips.Id, twoDubs, hd, sd, episode, show, clip, silent, removed, channel);
    }

    private static async Task<(LiveTvApiRig Rig, Scene Scene)> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var seed = new ScheduleSeed();
        var scene = Seed(seed, rig.AdminId);
        await rig.SaveAsync(seed);
        return (rig, scene);
    }

    private static string PinUrl(Scene scene, Guid itemId) => $"/channels/{scene.Channel.Id}/audio-pins/{itemId}";

    private static async Task<List<ChannelAudioPin>> PinsAsync(LiveTvApiRig rig)
    {
        await using var lease = await rig.ContextAsync();
        return await lease.Db.ChannelAudioPins.AsNoTracking().OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync(Ct);
    }

    private static IReadOnlyList<ChannelAudioTrack> HdTracks =>
    [
        new(1, "ger", "Kinofassung", 6, "ac3", true),
        new(2, "ger", "Comedy", 2, "aac", false),
        new(3, "eng", null, 6, "eac3", false),
    ];

    private static IReadOnlyList<ChannelAudioVersion> Versions(Scene scene) =>
    [
        new(scene.Hd.Id, true, null, 1080, TimeSpan.FromMinutes(30).Ticks),
        new(scene.Sd.Id, false, null, 720, TimeSpan.FromMinutes(30).Ticks),
    ];

    private static void AssertTracks(ChannelAudioTracks expected, ChannelAudioTracks actual)
    {
        Assert.Equal((expected.ItemId, expected.Title, expected.MediaVersionId, expected.PinnedIndex, expected.RuleIndex),
            (actual.ItemId, actual.Title, actual.MediaVersionId, actual.PinnedIndex, actual.RuleIndex));
        Assert.Equal(expected.Versions, actual.Versions);
        Assert.Equal(expected.Tracks, actual.Tracks);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Get_tracks_lists_the_playable_versions_the_tracks_of_the_default_or_named_version_and_the_rule_track(DatabaseKind kind)
    {
        var (rig, scene) = await StartAsync(kind, postgres);
        await using var _ = rig;

        var byDefault = await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Get, PinUrl(scene, scene.TwoDubs.Id)));
        var sd = await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Get, PinUrl(scene, scene.TwoDubs.Id) + $"?mediaVersionId={scene.Sd.Id}"));
        var silent = await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Get, PinUrl(scene, scene.Silent.Id)));
        var unknownVersion = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Get,
            PinUrl(scene, scene.TwoDubs.Id) + $"?mediaVersionId={Guid.CreateVersion7()}"));
        var episode = await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Get, PinUrl(scene, scene.Episode.Id)));

        AssertTracks(new ChannelAudioTracks(scene.TwoDubs.Id, "Two Dubs", scene.Hd.Id, Versions(scene), HdTracks, null, 1), byDefault);
        AssertTracks(new ChannelAudioTracks(scene.TwoDubs.Id, "Two Dubs", scene.Sd.Id, Versions(scene),
            [new(1, "ger", "Kinofassung", 6, "ac3", true), new(2, "eng", null, 6, "eac3", false)], null, 1), sd);
        Assert.Empty(silent.Tracks);
        Assert.Null(silent.RuleIndex);
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "mediaVersionId"), unknownVersion);
        Assert.Equal("Show - S01E02 - Pilot", episode.Title);
        Assert.Equal([new ChannelAudioTrack(1, "eng", null, 2, "aac", true)], episode.Tracks);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rule_index_follows_the_channel_language(DatabaseKind kind)
    {
        var (rig, scene) = await StartAsync(kind, postgres);
        await using var _ = rig;
        var channel = await rig.ReadAsync<ChannelView>(await rig.SendAsync(HttpMethod.Get, $"/channels/{scene.Channel.Id}"));
        await rig.ReadAsync<ChannelView>(await rig.SendAsync(HttpMethod.Patch, $"/channels/{scene.Channel.Id}",
            new { version = channel.Version, audioLanguage = "en" }));

        var tracks = await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Get, PinUrl(scene, scene.TwoDubs.Id)));

        Assert.Equal(3, tracks.RuleIndex);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Put_creates_then_replaces_the_pin_a_repeat_changes_nothing_and_only_changes_raise_updated(DatabaseKind kind)
    {
        var (rig, scene) = await StartAsync(kind, postgres);
        await using var _ = rig;
        var url = PinUrl(scene, scene.TwoDubs.Id);
        rig.ClearRecorded();

        var created = await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Put, url, new { streamIndex = 2 }));
        var eventsAfterCreate = rig.Events.ToList();
        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        var repeated = await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Put, url, new { streamIndex = 2 }));
        var afterRepeat = await PinsAsync(rig);
        var eventsAfterRepeat = rig.Events.Count;
        var replaced = await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Put, url, new { streamIndex = 2, mediaVersionId = scene.Sd.Id }));

        AssertTracks(new ChannelAudioTracks(scene.TwoDubs.Id, "Two Dubs", scene.Hd.Id, Versions(scene), HdTracks, 2, 1), created);
        AssertTracks(created, repeated);
        var updated = Assert.Single(eventsAfterCreate);
        Assert.Equal((scene.Channel.Id, ChannelChange.Updated), (updated.ChannelId, updated.Change));
        var stored = Assert.Single(afterRepeat);
        Assert.Equal((scene.Channel.Id, scene.TwoDubs.Id, 2, "ger", "Comedy", (int?)2, LiveTvApiRig.Now, LiveTvApiRig.Now),
            (stored.ChannelId, stored.ItemId, stored.StreamIndex, stored.Language, stored.Title, stored.Channels, stored.CreatedAt, stored.UpdatedAt));
        Assert.Equal(1, eventsAfterRepeat);
        Assert.Equal((scene.Sd.Id, (int?)2, (int?)1), (replaced.MediaVersionId, replaced.PinnedIndex, replaced.RuleIndex));
        var after = Assert.Single(await PinsAsync(rig));
        Assert.Equal((2, "eng", (string?)null, (int?)6, LiveTvApiRig.Now, LiveTvApiRig.Now.AddMinutes(5)),
            (after.StreamIndex, after.Language, after.Title, after.Channels, after.CreatedAt, after.UpdatedAt));
        Assert.Equal(2, rig.Events.Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task List_shows_titles_tracks_and_matched_and_lists_a_removed_item_hidden(DatabaseKind kind)
    {
        var (rig, scene) = await StartAsync(kind, postgres);
        await using var _ = rig;
        await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Put, PinUrl(scene, scene.TwoDubs.Id), new { streamIndex = 2 }));
        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Put, PinUrl(scene, scene.Episode.Id), new { streamIndex = 1 }));
        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Put, PinUrl(scene, scene.Clip.Id), new { streamIndex = 1 }));
        await using (var lease = await rig.ContextAsync())
        {
            lease.Db.ChannelAudioPins.Add(new ChannelAudioPin
            {
                ChannelId = scene.Channel.Id, ItemId = scene.Removed.Id, StreamIndex = 1, Language = "ger", Channels = 2,
                CreatedAt = LiveTvApiRig.Now.AddMinutes(1), UpdatedAt = LiveTvApiRig.Now.AddMinutes(1),
            });
            await lease.Db.SaveChangesAsync(Ct);
        }

        var list = await rig.ReadAsync<ChannelAudioPinList>(await rig.SendAsync(HttpMethod.Get, $"/channels/{scene.Channel.Id}/audio-pins"));

        Assert.Equal(
            [
                new ChannelAudioPinView(scene.TwoDubs.Id, "Two Dubs", false, 2, "ger", "Comedy", 2, false),
                new ChannelAudioPinView(scene.Episode.Id, "Show - S01E02 - Pilot", false, 1, "eng", null, 2, true),
                new ChannelAudioPinView(scene.Clip.Id, "Ident", false, 1, null, null, 2, true),
                new ChannelAudioPinView(scene.Removed.Id, null, true, 1, "ger", null, 2, null),
            ],
            list.Items);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_pin_on_every_version_counts_as_matched(DatabaseKind kind)
    {
        var (rig, scene) = await StartAsync(kind, postgres);
        await using var _ = rig;
        await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Put, PinUrl(scene, scene.TwoDubs.Id), new { streamIndex = 3 }));

        var list = await rig.ReadAsync<ChannelAudioPinList>(await rig.SendAsync(HttpMethod.Get, $"/channels/{scene.Channel.Id}/audio-pins"));
        var sd = await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Get, PinUrl(scene, scene.TwoDubs.Id) + $"?mediaVersionId={scene.Sd.Id}"));

        Assert.Equal([new ChannelAudioPinView(scene.TwoDubs.Id, "Two Dubs", false, 3, "eng", null, 6, true)], list.Items);
        Assert.Equal(2, sd.PinnedIndex);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Put_refuses_a_missing_or_wrong_index_and_items_that_cannot_be_pinned(DatabaseKind kind)
    {
        var (rig, scene) = await StartAsync(kind, postgres);
        await using var _ = rig;

        async Task<(HttpStatusCode, string?, string?)> PutAsync(Guid itemId, object? body) =>
            await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Put, PinUrl(scene, itemId), body));

        var invalid = (HttpStatusCode.BadRequest, (string?)"request.invalid", (string?)"streamIndex");
        var notFound = (HttpStatusCode.NotFound, (string?)"item.not_found", (string?)null);
        Assert.Equal(invalid, await PutAsync(scene.TwoDubs.Id, null));
        Assert.Equal(invalid, await PutAsync(scene.TwoDubs.Id, new { }));
        Assert.Equal(invalid, await PutAsync(scene.TwoDubs.Id, new { streamIndex = 0 }));
        Assert.Equal(invalid, await PutAsync(scene.TwoDubs.Id, new { streamIndex = 9 }));
        Assert.Equal(invalid, await PutAsync(scene.TwoDubs.Id, new { streamIndex = 3, mediaVersionId = scene.Sd.Id }));
        Assert.Equal(invalid, await PutAsync(scene.Silent.Id, new { streamIndex = 1 }));
        Assert.Equal((HttpStatusCode.BadRequest, (string?)"request.invalid", (string?)"mediaVersionId"),
            await PutAsync(scene.TwoDubs.Id, new { streamIndex = 1, mediaVersionId = scene.Episode.Id }));
        Assert.Equal(notFound, await PutAsync(scene.Removed.Id, new { streamIndex = 1 }));
        Assert.Equal(notFound, await PutAsync(scene.Show.Id, new { streamIndex = 1 }));
        Assert.Equal(notFound, await PutAsync(Guid.CreateVersion7(), new { streamIndex = 1 }));
        Assert.Equal(notFound, await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Get, PinUrl(scene, scene.Removed.Id))));
        Assert.Empty(await PinsAsync(rig));
        Assert.Empty(rig.Events);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_route_is_403_for_a_viewer_who_cannot_edit_and_404_for_one_who_cannot_see_the_channel(DatabaseKind kind)
    {
        var (rig, scene) = await StartAsync(kind, postgres);
        await using var _ = rig;
        var viewer = await rig.UserAsync(libraries: [scene.Movies]);
        var stranger = await rig.UserAsync(libraries: [scene.Movies]);
        await using (var lease = await rig.ContextAsync())
        {
            await lease.Db.Channels.Where(c => c.Id == scene.Channel.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.Visibility, ChannelVisibility.Selected), Ct);
            lease.Db.ChannelMembers.Add(new ChannelMember { ChannelId = scene.Channel.Id, UserId = viewer });
            lease.Db.ChannelLibraries.Add(new ChannelLibrary { ChannelId = scene.Channel.Id, LibraryId = scene.Movies });
            await lease.Db.SaveChangesAsync(Ct);
        }
        var see = await rig.SendAsync(HttpMethod.Get, $"/channels/{scene.Channel.Id}", userId: viewer);
        Assert.Equal(HttpStatusCode.OK, see.StatusCode);

        async Task<IReadOnlyList<(HttpStatusCode, string?, string?)>> AllAsync(Guid userId) =>
        [
            await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Get, $"/channels/{scene.Channel.Id}/audio-pins", userId: userId)),
            await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Get, PinUrl(scene, scene.TwoDubs.Id), userId: userId)),
            await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Put, PinUrl(scene, scene.TwoDubs.Id), new { streamIndex = 2 }, userId)),
            await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Delete, PinUrl(scene, scene.TwoDubs.Id), userId: userId)),
        ];

        Assert.All(await AllAsync(viewer), r => Assert.Equal((HttpStatusCode.Forbidden, (string?)LiveTvErrors.EditForbidden, (string?)null), r));
        Assert.All(await AllAsync(stranger), r => Assert.Equal((HttpStatusCode.NotFound, (string?)LiveTvErrors.ChannelNotFound, (string?)null), r));
        Assert.Empty(await PinsAsync(rig));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_owner_sees_a_pin_on_an_item_hidden_from_them_without_title_and_can_delete_it(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        await rig.SetCreatorsAsync(LiveTvCreators.AdminsAndAllowed);
        var seed = new ScheduleSeed();
        var scene = Seed(seed, rig.AdminId);
        await rig.SaveAsync(seed);
        var owner = await rig.UserAsync(canCreate: true, libraries: [scene.Movies]);
        var channel = await rig.CreateChannelAsync("Own", userId: owner);
        await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Put, $"/channels/{channel.Id}/audio-pins/{scene.Clip.Id}", new { streamIndex = 1 }));
        rig.ClearRecorded();

        var list = await rig.ReadAsync<ChannelAudioPinList>(await rig.SendAsync(HttpMethod.Get, $"/channels/{channel.Id}/audio-pins", userId: owner));
        var tracks = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Get, $"/channels/{channel.Id}/audio-pins/{scene.Clip.Id}", userId: owner));
        var put = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Put, $"/channels/{channel.Id}/audio-pins/{scene.Clip.Id}",
            new { streamIndex = 1 }, owner));
        var deleted = await rig.SendAsync(HttpMethod.Delete, $"/channels/{channel.Id}/audio-pins/{scene.Clip.Id}", userId: owner);

        Assert.Equal([new ChannelAudioPinView(scene.Clip.Id, null, true, 1, null, null, 2, null)], list.Items);
        Assert.Equal((HttpStatusCode.NotFound, (string?)"item.not_found", (string?)null), tracks);
        Assert.Equal((HttpStatusCode.NotFound, (string?)"item.not_found", (string?)null), put);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(await PinsAsync(rig));
        var updated = Assert.Single(rig.Events);
        Assert.Equal((channel.Id, ChannelChange.Updated), (updated.ChannelId, updated.Change));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Delete_is_204_with_and_without_a_pin_and_raises_updated_only_when_one_went(DatabaseKind kind)
    {
        var (rig, scene) = await StartAsync(kind, postgres);
        await using var _ = rig;
        await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Put, PinUrl(scene, scene.TwoDubs.Id), new { streamIndex = 2 }));
        await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Put, PinUrl(scene, scene.Episode.Id), new { streamIndex = 1 }));
        rig.ClearRecorded();

        var first = await rig.SendAsync(HttpMethod.Delete, PinUrl(scene, scene.TwoDubs.Id));
        var second = await rig.SendAsync(HttpMethod.Delete, PinUrl(scene, scene.TwoDubs.Id));

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent), (first.StatusCode, second.StatusCode));
        var remaining = Assert.Single(await PinsAsync(rig));
        Assert.Equal(scene.Episode.Id, remaining.ItemId);
        var updated = Assert.Single(rig.Events);
        Assert.Equal((scene.Channel.Id, ChannelChange.Updated), (updated.ChannelId, updated.Change));
        var tracks = await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Get, PinUrl(scene, scene.TwoDubs.Id)));
        Assert.Null(tracks.PinnedIndex);
        Assert.Empty(rig.Requests.Requests);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_channel_holds_1000_pins_the_1001st_is_409_and_a_pinned_item_can_still_change(DatabaseKind kind)
    {
        var (rig, scene) = await StartAsync(kind, postgres);
        await using var _ = rig;
        var seed = new ScheduleSeed();
        var filler = seed.Library(LibraryTypeNames.Movies);
        for (var i = 0; i < ChannelAudioPin.MaxPerChannel - 1; i++)
        {
            var item = seed.Item(filler, VideoKinds.Movie, $"Filler {i}");
            seed.Add(new ChannelAudioPin
            {
                ChannelId = scene.Channel.Id, ItemId = item.Id, StreamIndex = 1, CreatedAt = ScheduleSeed.T0, UpdatedAt = ScheduleSeed.T0,
            });
        }
        await rig.SaveAsync(seed);

        var last = await rig.SendAsync(HttpMethod.Put, PinUrl(scene, scene.TwoDubs.Id), new { streamIndex = 2 });
        rig.ClearRecorded();
        var full = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Put, PinUrl(scene, scene.Episode.Id), new { streamIndex = 1 }));
        var change = await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Put, PinUrl(scene, scene.TwoDubs.Id), new { streamIndex = 3 }));

        Assert.Equal(HttpStatusCode.OK, last.StatusCode);
        Assert.Equal((HttpStatusCode.Conflict, (string?)LiveTvErrors.AudioPinsFull, (string?)null), full);
        Assert.Equal(3, change.PinnedIndex);
        await using var lease = await rig.ContextAsync();
        Assert.Equal(ChannelAudioPin.MaxPerChannel, await lease.Db.ChannelAudioPins.CountAsync(Ct));
        Assert.False(await lease.Db.ChannelAudioPins.AnyAsync(p => p.ItemId == scene.Episode.Id, Ct));
        Assert.Single(rig.Events);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_the_channel_removes_its_pins(DatabaseKind kind)
    {
        var (rig, scene) = await StartAsync(kind, postgres);
        await using var _ = rig;
        var other = await rig.CreateChannelAsync("Other");
        await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Put, PinUrl(scene, scene.TwoDubs.Id), new { streamIndex = 2 }));
        await rig.ReadAsync<ChannelAudioTracks>(await rig.SendAsync(HttpMethod.Put, $"/channels/{other.Id}/audio-pins/{scene.TwoDubs.Id}", new { streamIndex = 3 }));

        var deleted = await rig.SendAsync(HttpMethod.Delete, $"/channels/{scene.Channel.Id}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var remaining = Assert.Single(await PinsAsync(rig));
        Assert.Equal((other.Id, 3), (remaining.ChannelId, remaining.StreamIndex));
    }
}
