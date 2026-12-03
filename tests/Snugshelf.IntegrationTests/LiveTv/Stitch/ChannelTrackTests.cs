using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using static Snugshelf.IntegrationTests.LiveTv.Stitch.StitchKit;

namespace Snugshelf.IntegrationTests.LiveTv.Stitch;

/// <summary>
/// Channel track rules of <c>decide</c> with <c>channelId</c> (plan <c>m6-stitch</c>, D-13): the channel's audio language and
/// subtitle rule decide, never the viewer's preferences (second audio language <c>ger</c>, subtitles <c>always</c> in
/// <c>ger</c>) or UI language (<c>de</c>); a named track wins; series preferences are never written. The medium is a
/// generated MKV (audio <c>eng</c> default and <c>ger</c>, SRT <c>eng</c>) plus stream rows the generator cannot produce.
/// Both providers; skipped without ffmpeg.
/// </summary>
public sealed class ChannelTrackTests(PostgresFixture postgres)
{
    private const string Ui = "de";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Medium(AuthHost Host, AuthTokens Admin, PlaybackMedia Media, Guid EngAudio, Guid GerAudio, Guid GerAudioDefault,
        Guid EngSubtitle, Guid GerForced, Guid GerNormal) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();

        /// <summary>A channel with the rules and a program of the medium covering now.</summary>
        public async Task<Guid> ChannelAsync(string? audioLanguage, ChannelSubtitleRule rule, string? subtitleLanguage = null)
        {
            var channel = await CreateChannelAsync(Host, Admin, audioLanguage, rule, subtitleLanguage);
            await AddProgramAsync(Host, channel, Media.ItemId, Media.VersionId, Host.Clock.GetUtcNow() - TimeSpan.FromSeconds(1.5), TimeSpan.FromMinutes(10));
            return channel;
        }

        public Task<DecideResponse> DecideAsync(Guid? channel, Guid? audioStreamId = null) =>
            DecideOkAsync(Host, Admin, Media.ItemId, channel, positionTicks: 0, audioStreamId: audioStreamId, uiLanguage: Ui);
    }

    private async Task<Medium> StartAsync(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        try
        {
            var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin,
                new TestMediaSpec(Container: "mkv", Seconds: 4, AudioLanguages: ["eng", "ger"], EmbeddedSubtitleLanguage: "eng"), Ct);
            var generated = await StreamsAsync(host, media.VersionId);
            var engAudio = generated.Single(s => s.Type == MediaStreamType.Audio && s.Language == "eng");
            var gerAudio = generated.Single(s => s.Type == MediaStreamType.Audio && s.Language == "ger");
            var engSubtitle = generated.Single(s => s.Type == MediaStreamType.Subtitle);
            Assert.Equal((1, true, 2, false, 3), (engAudio.Index, engAudio.IsDefault, gerAudio.Index, gerAudio.IsDefault, engSubtitle.Index));
            var gerForced = await AddStreamAsync(host, media.VersionId, MediaStreamType.Subtitle, 4, "ger", "subrip", isForced: true);
            var gerAudioDefault = await AddStreamAsync(host, media.VersionId, MediaStreamType.Audio, 5, "ger", "aac", isDefault: true);
            var gerNormal = await AddStreamAsync(host, media.VersionId, MediaStreamType.Subtitle, 7, "ger", "subrip");
            await SetPrefsAsync(host, admin.UserId, new PlaybackPrefs("ger", SubtitleMode.Always, "ger"));
            return new Medium(host, admin, media, engAudio.Id, gerAudio.Id, gerAudioDefault, engSubtitle.Id, gerForced, gerNormal);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Channel_audio_language_and_subtitle_rule_off_win_over_the_viewer_preferences(DatabaseKind kind)
    {
        await using var medium = await StartAsync(kind);
        var channel = await medium.ChannelAsync("ger", ChannelSubtitleRule.Off);

        var viewer = await medium.DecideAsync(channel: null);
        var decided = await medium.DecideAsync(channel);

        Assert.Equal((medium.GerAudioDefault, medium.GerNormal), (viewer.AudioStreamId!.Value, viewer.SubtitleStreamId!.Value));
        Assert.Equal(medium.GerAudioDefault, decided.AudioStreamId);
        Assert.Null(decided.SubtitleStreamId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Of_two_tracks_in_the_channel_language_the_default_flag_wins_over_the_lower_index(DatabaseKind kind)
    {
        await using var medium = await StartAsync(kind);
        var channel = await medium.ChannelAsync("ger", ChannelSubtitleRule.Off);

        var decided = await medium.DecideAsync(channel);

        Assert.NotEqual(medium.GerAudio, decided.AudioStreamId);
        Assert.Equal(medium.GerAudioDefault, decided.AudioStreamId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_a_channel_audio_language_the_medium_default_audio_plays_not_the_viewer_language(DatabaseKind kind)
    {
        await using var medium = await StartAsync(kind);
        var channel = await medium.ChannelAsync(null, ChannelSubtitleRule.Off);

        var decided = await medium.DecideAsync(channel);

        Assert.Equal(medium.EngAudio, decided.AudioStreamId);
        Assert.Null(decided.SubtitleStreamId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Forced_takes_the_forced_track_of_the_audio_language_under_another_ui_language_and_none_without_one(DatabaseKind kind)
    {
        await using var medium = await StartAsync(kind);
        var channel = await medium.ChannelAsync("eng", ChannelSubtitleRule.Forced);

        var withoutEnglishForced = await medium.DecideAsync(channel);
        var engForced = await AddStreamAsync(medium.Host, medium.Media.VersionId, MediaStreamType.Subtitle, 6, "eng", "subrip", isForced: true);
        var withEnglishForced = await medium.DecideAsync(channel);

        Assert.Equal((medium.EngAudio, (Guid?)null), (withoutEnglishForced.AudioStreamId!.Value, withoutEnglishForced.SubtitleStreamId));
        Assert.Equal((medium.EngAudio, (Guid?)engForced), (withEnglishForced.AudioStreamId!.Value, withEnglishForced.SubtitleStreamId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Language_takes_the_normal_track_before_the_forced_one(DatabaseKind kind)
    {
        await using var medium = await StartAsync(kind);
        var channel = await medium.ChannelAsync("eng", ChannelSubtitleRule.Language, "ger");

        var decided = await medium.DecideAsync(channel);

        Assert.Equal((medium.EngAudio, (Guid?)medium.GerNormal), (decided.AudioStreamId!.Value, decided.SubtitleStreamId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Language_with_a_missing_or_an_empty_subtitle_language_decides_no_subtitle(DatabaseKind kind)
    {
        await using var medium = await StartAsync(kind);
        var missing = await medium.ChannelAsync("eng", ChannelSubtitleRule.Language, "fre");
        var empty = await medium.ChannelAsync("eng", ChannelSubtitleRule.Language, "eng");
        await ClearSubtitleLanguageAsync(medium.Host, empty);

        var byMissing = await medium.DecideAsync(missing);
        var byEmpty = await medium.DecideAsync(empty);

        Assert.Null(byMissing.SubtitleStreamId);
        Assert.Null(byEmpty.SubtitleStreamId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_audio_track_named_in_the_request_wins_over_the_channel_language(DatabaseKind kind)
    {
        await using var medium = await StartAsync(kind);
        var channel = await medium.ChannelAsync("ger", ChannelSubtitleRule.Off);

        var decided = await medium.DecideAsync(channel, audioStreamId: medium.EngAudio);

        Assert.Equal(medium.EngAudio, decided.AudioStreamId);
        Assert.Null(decided.SubtitleStreamId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_channel_decide_of_an_episode_writes_no_series_preferences_even_for_a_named_track(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var show = await PlaybackHarness.AddShowAsync(host, admin, [1], Ct);
        var episode = show.Episodes[0];
        var japanese = (await StreamsAsync(host, episode.VersionId)).Single(s => s.Language == "jpn").Id;
        var channel = await CreateChannelAsync(host, admin, "eng", ChannelSubtitleRule.Language, "ger");
        await AddProgramAsync(host, channel, episode.ItemId, episode.VersionId, host.Clock.GetUtcNow() - TimeSpan.FromSeconds(1.5), TimeSpan.FromMinutes(10));

        var byChannel = await DecideOkAsync(host, admin, episode.ItemId, channel, positionTicks: 0, audioStreamId: japanese, uiLanguage: Ui);
        var rowsAfterChannel = await ShowPrefsCountAsync(host);
        await DecideOkAsync(host, admin, episode.ItemId, channelId: null, positionTicks: 0, audioStreamId: japanese, uiLanguage: Ui);

        Assert.Equal(japanese, byChannel.AudioStreamId);
        Assert.Equal(0, rowsAfterChannel);
        Assert.Equal(1, await ShowPrefsCountAsync(host));
    }

    private static async Task<int> ShowPrefsCountAsync(AuthHost host)
    {
        await using var db = await host.DbAsync(Ct);
        return await db.UserShowPrefs.CountAsync(Ct);
    }
}
