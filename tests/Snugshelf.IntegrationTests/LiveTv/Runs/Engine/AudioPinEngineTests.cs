using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Playback.Transcode;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Engine;

/// <summary>
/// A channel's audio pin (D143) in a real live HLS run: the pinned track plays instead of the one the channel rule picks.
/// Real FFmpeg, both providers.
/// </summary>
[Collection(typeof(TranscodeCollection))]
public sealed class AudioPinEngineTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_pin_on_the_second_of_two_tracks_in_the_channel_language_plays_that_track(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        var media = await rig.AddMediaAsync("Two German tracks", new LiveMediaSpec(30, AudioLanguages: ["ger", "ger"], AudioFrequencies: [440, 1000]));
        await rig.ReplaceProgramsAsync([(media, 24, 0, ProgramRole.Content)]);
        await rig.EditChannelAsync(c => c.AudioLanguage = "ger");
        await rig.PinAudioAsync(media, 2);
        await rig.MoveToAsync(rig.At(1));
        var live = await rig.PlayLiveAsync();
        var playlist = await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence >= 2);

        var probe = await rig.ProbeFileAsync(live.Url, playlist.Segments.Where(s => s.Sequence <= 2));
        var pinned = await LiveProbe.BandRmsDbAsync(probe, 1000, Ct);
        var other = await LiveProbe.BandRmsDbAsync(probe, 440, Ct);

        Assert.True(pinned - other >= 20, $"RMS around 1000 Hz {pinned} dB, around 440 Hz {other} dB");
    }
}
