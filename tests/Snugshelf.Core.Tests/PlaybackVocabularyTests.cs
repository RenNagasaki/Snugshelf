using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;

namespace Snugshelf.Core.Tests;

/// <summary>Vokabular der Wiedergabe (D81, B-7): Tabelle <c>tests/fixtures/playback/codecs.tsv</c>, Sprachen, Profil, Präferenzen, JSON.</summary>
public sealed class PlaybackVocabularyTests
{
    private static readonly string TablePath = Path.Combine(AppContext.BaseDirectory, "fixtures", "codecs.tsv");

    private static IEnumerable<string[]> Lines() =>
        File.ReadLines(TablePath).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'));

    public static TheoryData<string, string, string> Rows()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var parts in Lines())
            data.Add(parts[0], parts[1], parts[2]);
        return data;
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void Scan_names_map_to_the_vocabulary(string kind, string name, string expected)
    {
        var actual = kind switch
        {
            "container" => MediaCodecNames.Container(name),
            "video" => MediaCodecNames.FromProbe(MediaStreamType.Video, name),
            "audio" => MediaCodecNames.FromProbe(MediaStreamType.Audio, name),
            _ => MediaCodecNames.FromProbe(MediaStreamType.Subtitle, name),
        };

        Assert.Equal(expected == "-" ? null : expected, actual);
    }

    [Fact]
    public void Every_vocabulary_value_appears_in_the_table()
    {
        var mapped = Lines().Select(r => r[2]).ToHashSet(StringComparer.Ordinal);
        var all = MediaContainers.All.Except([MediaContainers.HlsFmp4]).Concat(VideoCodecs.All).Concat(AudioCodecs.All).Concat(SubtitleFormats.All);

        Assert.All(all, value => Assert.Contains(value, mapped));
    }

    [Theory]
    [InlineData("deu", "ger")]
    [InlineData("ger", "ger")]
    [InlineData("GER", "ger")]
    [InlineData("fra", "fre")]
    [InlineData("de", "ger")]
    [InlineData("de-AT", "ger")]
    [InlineData("eng", "eng")]
    [InlineData("und", null)]
    [InlineData("", null)]
    [InlineData("klingon-x", null)]
    public void Languages_normalize_to_iso_639_2_b(string input, string? expected) =>
        Assert.Equal(expected, PlaybackLanguages.Normalize(input));

    [Fact]
    public void Languages_map_to_bcp47_in_one_place()
    {
        Assert.Equal("de", PlaybackLanguages.ToBcp47("deu"));
        Assert.Equal("en", PlaybackLanguages.ToBcp47("eng"));
        Assert.True(PlaybackLanguages.Same("deu", "ger"));
        Assert.False(PlaybackLanguages.Same(null, null));
    }

    [Fact]
    public void Device_profile_accepts_only_vocabulary()
    {
        Assert.Null(new DeviceProfile(["mp4", "hls-fmp4"], [new VideoCodecProfile("h264")], [new AudioCodecProfile("aac", 6)],
            new SubtitleProfile(["webvtt"]), 20_000_000, "2160p").Validate());
        Assert.NotNull(new DeviceProfile(["matroska,webm"]).Validate());
        Assert.NotNull(new DeviceProfile(Video: [new VideoCodecProfile("hevc10")]).Validate());
        Assert.NotNull(new DeviceProfile(Subtitles: new SubtitleProfile(["pgs"])).Validate());
        Assert.NotNull(new DeviceProfile(MaxResolution: "4k").Validate());
        Assert.NotNull(new DeviceProfile(MaxBitrate: -1).Validate());
        Assert.Null(new DeviceProfile(Video: [new VideoCodecProfile("h264", Profiles: ["High", "high 10"], MaxBitDepth: 10)]).Validate());
        Assert.NotNull(new DeviceProfile(Video: [new VideoCodecProfile("h264", Profiles: ["Main 10"])]).Validate());
        Assert.NotNull(new DeviceProfile(Video: [new VideoCodecProfile("mpeg2", Profiles: ["Main"])]).Validate());
        Assert.NotNull(new DeviceProfile(Video: [new VideoCodecProfile("hevc", MaxBitDepth: 7)]).Validate());
        Assert.NotNull(new DeviceProfile(Video: [new VideoCodecProfile("hevc", MaxBitDepth: 17)]).Validate());
    }

    [Fact]
    public void Preferences_normalize_and_round_trip_as_json()
    {
        var (prefs, error) = new PlaybackPrefs("deu", SubtitleMode.ForeignAudio, "en", MaxQualities.P1080).Normalize();

        Assert.Null(error);
        Assert.Equal(new PlaybackPrefs("ger", SubtitleMode.ForeignAudio, "eng", "1080p"), prefs);
        var json = PlaybackJson.Serialize(prefs!);
        Assert.Contains("\"foreignAudio\"", json, StringComparison.Ordinal);
        Assert.Equal(prefs, PlaybackJson.ReadPrefs(json));
        Assert.Null(PlaybackJson.Serialize(PlaybackPrefs.Empty));
        Assert.Equal(PlaybackPrefs.Empty, PlaybackJson.ReadPrefs("{kaputt"));
        Assert.NotNull(new PlaybackPrefs(MaxQuality: "4k").Normalize().Error);
    }

    [Fact]
    public void Decision_round_trips_as_json()
    {
        var decision = new PlaybackDecision(PlaybackMode.Transcode, [PlaybackReasons.AudioCodecUnsupported], Guid.CreateVersion7(),
            Guid.CreateVersion7(), null, Burn: false, MediaContainers.HlsFmp4, VideoCodecs.H264, AudioCodecs.Aac, 8_000_000, "1080p");

        var json = PlaybackJson.Serialize(decision);

        Assert.Contains("\"transcode\"", json, StringComparison.Ordinal);
        var read = PlaybackJson.ReadDecision(json)!;
        Assert.Equal(decision.Reasons, read.Reasons);
        Assert.Equal(decision with { Reasons = read.Reasons }, read);
    }

    [Fact]
    public void Remote_bitrate_limit_caps_the_effective_bitrate()
    {
        var user = new User { Name = "u", NameKey = "u", PasswordHash = "x", MaxRemoteBitrate = 4_000_000 };
        var device = new Device { Name = "d", Platform = "web" };

        Assert.Equal(4_000_000, new PlaybackContext(user, device, true, 20_000_000, PlaybackPrefs.Empty, null, TranscodeCapabilities.Software).EffectiveMaxBitrate);
        Assert.Equal(20_000_000, new PlaybackContext(user, device, false, 20_000_000, PlaybackPrefs.Empty, null, TranscodeCapabilities.Software).EffectiveMaxBitrate);
        Assert.Null(new PlaybackContext(user, device, false, null, PlaybackPrefs.Empty, null, TranscodeCapabilities.Software).EffectiveMaxBitrate);
    }
}
