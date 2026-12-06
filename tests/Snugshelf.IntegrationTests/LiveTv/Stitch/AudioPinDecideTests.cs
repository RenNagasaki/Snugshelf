using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using static Snugshelf.IntegrationTests.LiveTv.Stitch.StitchKit;

namespace Snugshelf.IntegrationTests.LiveTv.Stitch;

/// <summary>
/// Channel audio pins (D143) in <c>decide</c> with <c>channelId</c>: the pinned track plays instead of the channel rule's,
/// whatever schedule entry delivers the item, a re-decide of a running session keeps its track (D133) and the next tune-in
/// takes the pin. The medium is a generated MKV with two German tracks (index 1 default, index 2). Both providers;
/// skipped without ffmpeg.
/// </summary>
public sealed class AudioPinDecideTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Medium(AuthHost Host, AuthTokens Admin, PlaybackMedia Media, MediaStream First, MediaStream Second) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();

        public Task<DecideResponse> DecideAsync(Guid channel, Guid? sessionId = null) =>
            DecideOkAsync(Host, Admin, Media.ItemId, channel, positionTicks: 0, sessionId: sessionId);
    }

    private async Task<Medium> StartAsync(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        try
        {
            var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin,
                new TestMediaSpec(Container: "mkv", Seconds: 4, AudioLanguages: ["ger", "ger"]), Ct);
            var audio = (await StreamsAsync(host, media.VersionId)).Where(s => s.Type == MediaStreamType.Audio).ToList();
            Assert.Equal([(1, true), (2, false)], audio.Select(s => (s.Index, s.IsDefault)));
            return new Medium(host, admin, media, audio[0], audio[1]);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task PinAsync(AuthHost host, Guid channelId, Guid itemId, MediaStream stream)
    {
        var pin = AudioPinRef.Of(AudioCandidate.From(stream));
        var now = host.Clock.GetUtcNow();
        await using var db = await host.DbAsync(Ct);
        db.ChannelAudioPins.Add(new ChannelAudioPin
        {
            ChannelId = channelId, ItemId = itemId, StreamIndex = pin.StreamIndex, Language = pin.Language, Title = pin.Title, Channels = pin.Channels,
            CreatedAt = now, UpdatedAt = now,
        });
        await db.SaveChangesAsync(Ct);
    }

    private static async Task<Guid> PlaylistEntryAsync(AuthHost host, AuthTokens owner, Guid channelId, Guid itemId)
    {
        var now = host.Clock.GetUtcNow();
        var playlist = new Playlist { UserId = owner.UserId, Name = "Pinned list", CreatedAt = now, UpdatedAt = now };
        var block = new ScheduleBlock { ChannelId = channelId, Index = 0, Days = WeekDays.Monday, StartLocal = new TimeOnly(6, 0) };
        var entry = new ScheduleEntry
        {
            BlockId = block.Id, Index = 0, SourceKind = ScheduleSourceKind.Playlist, SourcePlaylistId = playlist.Id, Order = ScheduleOrder.Chronological,
            PlayMode = SchedulePlayMode.One,
        };
        await using var db = await host.DbAsync(Ct);
        db.AddRange(playlist, new PlaylistEntry { PlaylistId = playlist.Id, ItemId = itemId, Position = 0, AddedAt = now }, block, entry);
        await db.SaveChangesAsync(Ct);
        return entry.Id;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_channel_decide_of_a_pinned_movie_plays_the_pinned_track_and_another_channel_keeps_its_rule(DatabaseKind kind)
    {
        await using var medium = await StartAsync(kind);
        var pinned = await CreateChannelAsync(medium.Host, medium.Admin, "ger");
        var other = await CreateChannelAsync(medium.Host, medium.Admin, "ger");
        var start = medium.Host.Clock.GetUtcNow() - TimeSpan.FromSeconds(1.5);
        await AddProgramAsync(medium.Host, pinned, medium.Media.ItemId, medium.Media.VersionId, start, TimeSpan.FromMinutes(10));
        await AddProgramAsync(medium.Host, other, medium.Media.ItemId, medium.Media.VersionId, start, TimeSpan.FromMinutes(10));
        await PinAsync(medium.Host, pinned, medium.Media.ItemId, medium.Second);

        var onPinned = await medium.DecideAsync(pinned);
        var onOther = await medium.DecideAsync(other);

        Assert.Equal(medium.Second.Id, onPinned.AudioStreamId);
        Assert.Equal(medium.First.Id, onOther.AudioStreamId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_pin_applies_when_the_movie_comes_through_a_playlist_entry(DatabaseKind kind)
    {
        await using var medium = await StartAsync(kind);
        var channel = await CreateChannelAsync(medium.Host, medium.Admin, "ger");
        var entry = await PlaylistEntryAsync(medium.Host, medium.Admin, channel, medium.Media.ItemId);
        await AddProgramAsync(medium.Host, channel, medium.Media.ItemId, medium.Media.VersionId, medium.Host.Clock.GetUtcNow() - TimeSpan.FromSeconds(1.5),
            TimeSpan.FromMinutes(10), entry);
        await PinAsync(medium.Host, channel, medium.Media.ItemId, medium.Second);

        var decided = await medium.DecideAsync(channel);

        Assert.Equal(medium.Second.Id, decided.AudioStreamId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_re_decide_with_the_session_after_a_new_pin_keeps_the_old_track_and_the_next_tune_in_takes_the_pin(DatabaseKind kind)
    {
        await using var medium = await StartAsync(kind);
        var channel = await CreateChannelAsync(medium.Host, medium.Admin, "ger");
        await AddProgramAsync(medium.Host, channel, medium.Media.ItemId, medium.Media.VersionId, medium.Host.Clock.GetUtcNow() - TimeSpan.FromSeconds(1.5),
            TimeSpan.FromMinutes(10));

        var before = await medium.DecideAsync(channel);
        await PinAsync(medium.Host, channel, medium.Media.ItemId, medium.Second);
        var redecided = await medium.DecideAsync(channel, before.SessionId);
        var tunedIn = await medium.DecideAsync(channel);

        Assert.Equal(medium.First.Id, before.AudioStreamId);
        Assert.Equal((before.SessionId, medium.First.Id), (redecided.SessionId, redecided.AudioStreamId!.Value));
        Assert.NotEqual(before.SessionId, tunedIn.SessionId);
        Assert.Equal(medium.Second.Id, tunedIn.AudioStreamId);
    }
}
