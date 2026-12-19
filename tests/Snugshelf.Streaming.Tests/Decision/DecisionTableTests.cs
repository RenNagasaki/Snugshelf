using System.Globalization;
using System.Text.Json;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Streaming.Decision;

namespace Snugshelf.Streaming.Tests.Decision;

/// <summary>
/// Entscheidungstabelle <c>tests/fixtures/playback/decisions/decisions.tsv</c> (Plan <c>m3-direct</c>, wie die Parser-Tabelle
/// des Scanners): Profil, Version, Spuren und Präferenzen → Modus, Spuren, Burn, Zielfelder, Begründungen und das an der
/// Serie Gemerkte. Ein Lauf meldet alle abweichenden Zeilen auf einmal. Spalten im Kopf der Datei.
/// </summary>
public sealed class DecisionTableTests
{
    private static readonly string TablePath = Path.Combine(AppContext.BaseDirectory, "fixtures", "playback", "decisions", "decisions.tsv");

    private static readonly Guid ShowId = Guid.Parse("00000000-0000-0000-0000-00000000005e");

    private static IEnumerable<string[]> Rows() => File.ReadLines(TablePath)
        .Where(l => l.Length > 0 && !l.StartsWith('#'))
        .Select(l => l.Split('\t'));

    [Fact]
    public void Every_case_of_the_table_decides_as_expected()
    {
        var profiles = Rows().Where(r => r[0] == "profile")
            .ToDictionary(r => r[1], r => JsonSerializer.Deserialize<DeviceProfile>(r[2], PlaybackJson.Options)!, StringComparer.Ordinal);
        var decider = new PlaybackDecider();
        var failures = new List<string>();
        var cases = 0;
        foreach (var row in Rows().Where(r => r[0] == "case"))
        {
            cases++;
            Assert.True(row.Length == 7, $"{row[1]}: 7 columns expected, got {row.Length}");
            var (name, profileName, versionText, streamsText, contextText, expectText) = (row[1], row[2], row[3], row[4], row[5], row[6]);
            Assert.True(profiles.TryGetValue(profileName, out var profile), $"{name}: unknown profile {profileName}");
            Assert.Null(profile!.Validate());
            var (version, streams) = Version(versionText, streamsText);
            var context = Options(contextText);
            if (context.TryGetValue("size", out var size))
                Resize(version.Files[0], size);
            if (context.TryGetValue("parts", out var parts))
                AddParts(version, int.Parse(parts, CultureInfo.InvariantCulture));
            if (context.TryGetValue("partSize", out var partSize))
                version.Files.Skip(1).ToList().ForEach(f => Resize(f, partSize));
            // Audio der Teile (D88 Nachzug 2): rate = Abtastrate von Teil 1, partRate/partChannels = Teile ab 2.
            if (context.TryGetValue("rate", out var rate))
                Audio(version.Files[0]).ForEach(a => a.SampleRate = int.Parse(rate, CultureInfo.InvariantCulture));
            if (context.TryGetValue("partRate", out var partRate))
                version.Files.Skip(1).SelectMany(Audio).ToList().ForEach(a => a.SampleRate = int.Parse(partRate, CultureInfo.InvariantCulture));
            if (context.TryGetValue("partChannels", out var partChannels))
                version.Files.Skip(1).SelectMany(Audio).ToList().ForEach(a => a.Channels = int.Parse(partChannels, CultureInfo.InvariantCulture));
            var input = Input(profile, version, streams, context);
            var decision = decider.Decide(input);
            var show = decider.ShowPrefsFor(input, decision);
            var actual = Describe(decision, show, streams);
            foreach (var (key, expected) in Pairs(expectText))
            {
                Assert.True(actual.ContainsKey(key), $"{name}: unknown expectation {key}");
                if (actual[key] != expected)
                    failures.Add($"{name}\n    {key}: expected {expected}, actual {actual[key]}");
            }
            Assert.All(decision.Reasons, r => Assert.Contains(r, PlaybackReasons.All));
            if (decision.Mode == PlaybackMode.Remux)
                Assert.True(decision.VideoCopy, $"{name}: Remux without VideoCopy");
        }
        Assert.True(cases >= 40, $"Only {cases} cases.");
        Assert.True(failures.Count == 0, $"{failures.Count} differences:\n" + string.Join('\n', failures));
    }

    [Fact]
    public void Default_subtitle_mode_is_forced_and_series_wins()
    {
        var user = new User { Name = "u", NameKey = "u" };
        var device = new Device { Name = "d", Platform = "web" };
        var context = new PlaybackContext(user, device, false, null, PlaybackPrefs.Empty, null, TranscodeCapabilities.Software);
        Assert.Equal(SubtitleMode.Forced, TrackSelection.EffectiveSubtitleMode(context));
        context = context with { Prefs = new PlaybackPrefs(SubtitleMode: SubtitleMode.Always), ShowPrefs = new ShowPlaybackPrefs(ShowId, null, SubtitleMode.Off) };
        Assert.Equal(SubtitleMode.Off, TrackSelection.EffectiveSubtitleMode(context));
    }

    private static PlaybackDecisionInput Input(DeviceProfile profile, MediaVersion version, List<MediaStream> streams, Dictionary<string, string> o)
    {
        var user = new User
        {
            Name = "viewer", NameKey = "viewer",
            MaxRemoteBitrate = o.TryGetValue("maxRemote", out var maxRemote) ? long.Parse(maxRemote, CultureInfo.InvariantCulture) : null,
        };
        var device = new Device { Name = "test", Platform = "web" };
        SubtitleMode? Mode(string key) => o.TryGetValue(key, out var value) ? Enum.Parse<SubtitleMode>(value, ignoreCase: true) : null;
        var prefs = new PlaybackPrefs(o.GetValueOrDefault("audioLang"), Mode("subMode"), o.GetValueOrDefault("subLang"), o.GetValueOrDefault("maxQuality"));
        var show = o.ContainsKey("showAudio") || o.ContainsKey("showSub") || o.ContainsKey("showSubLang")
            ? new ShowPlaybackPrefs(ShowId, o.GetValueOrDefault("showAudio"), Mode("showSub"), o.GetValueOrDefault("showSubLang"))
            : null;
        var server = o.TryGetValue("targets", out var targets)
            ? TranscodeCapabilities.Software with { TargetVideoCodecs = targets.Split('|') }
            : TranscodeCapabilities.Software;
        long? requested = o.TryGetValue("maxBitrate", out var maxBitrate) ? long.Parse(maxBitrate, CultureInfo.InvariantCulture) : null;
        var context = new PlaybackContext(user, device, o.ContainsKey("remote"), PlaybackLimits.Min(requested, profile.MaxBitrate), prefs, show, server,
            PlaybackLanguages.Normalize(o.GetValueOrDefault("ui")));
        Guid? Pick(string key) => o.TryGetValue(key, out var index) ? streams[int.Parse(index, CultureInfo.InvariantCulture)].Id : null;
        return new PlaybackDecisionInput(context, version, profile, Pick("audio"), Pick("sub"), o.ContainsKey("subOff"));
    }

    private static (MediaVersion Version, List<MediaStream> Streams) Version(string versionText, string streamsText)
    {
        var v = versionText.Split(',');
        var version = new MediaVersion
        {
            Container = Empty(v[0]),
            Height = Empty(v[1]) is { } h ? int.Parse(h, CultureInfo.InvariantCulture) : null,
            Bitrate = Empty(v[2]) is { } b ? long.Parse(b, CultureInfo.InvariantCulture) : null,
            VideoRange = Empty(v[3]),
        };
        var file = new MediaFile { MediaVersionId = version.Id, Path = "/media/movie." + version.Container, MTime = DateTimeOffset.UnixEpoch };
        version.Files.Add(file);
        var streams = new List<MediaStream>();
        foreach (var (token, index) in streamsText.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select((t, i) => (t, i)))
        {
            var p = token.Split(':');
            var stream = new MediaStream { MediaFileId = file.Id, Index = index, Codec = p[1] };
            switch (p[0])
            {
                case "v":
                    stream.Type = MediaStreamType.Video;
                    stream.Profile = p.Length > 2 ? Empty(p[2])?.Replace('_', ' ') : null;
                    stream.BitDepth = p.Length > 3 && Empty(p[3]) is { } depth ? int.Parse(depth, CultureInfo.InvariantCulture) : null;
                    stream.Level = p.Length > 4 && Empty(p[4]) is { } level ? int.Parse(level, CultureInfo.InvariantCulture) : null;
                    break;
                case "a":
                    stream.Type = MediaStreamType.Audio;
                    stream.Channels = int.Parse(p[2], CultureInfo.InvariantCulture);
                    stream.Language = Empty(p[3]);
                    stream.IsDefault = p.Skip(4).Contains("default");
                    break;
                default:
                    stream.Type = MediaStreamType.Subtitle;
                    stream.Language = Empty(p[2]);
                    stream.IsForced = p.Skip(3).Contains("forced");
                    stream.IsDefault = p.Skip(3).Contains("default");
                    break;
            }
            streams.Add(stream);
            file.Streams.Add(stream);
        }
        return (version, streams);
    }

    /// <summary>Mehrteilige Version (D88): weitere Teile mit denselben Spuren, die erste Datei wird Teil 1.</summary>
    private static void AddParts(MediaVersion version, int count)
    {
        var first = version.Files[0];
        first.PartNumber = 1;
        for (var part = 2; part <= count; part++)
        {
            var file = new MediaFile { MediaVersionId = version.Id, Path = $"/media/movie-cd{part}.{version.Container}", MTime = DateTimeOffset.UnixEpoch, PartNumber = part };
            foreach (var stream in first.Streams)
            {
                file.Streams.Add(new MediaStream
                {
                    MediaFileId = file.Id, Index = stream.Index, Type = stream.Type, Codec = stream.Codec, Language = stream.Language,
                    Channels = stream.Channels, IsDefault = stream.IsDefault, IsForced = stream.IsForced, Profile = stream.Profile,
                    BitDepth = stream.BitDepth, Level = stream.Level, Width = stream.Width, Height = stream.Height, SampleRate = stream.SampleRate,
                });
            }
            version.Files.Add(file);
        }
    }

    private static List<MediaStream> Audio(MediaFile file) => [.. file.Streams.Where(s => s.Type == MediaStreamType.Audio)];

    /// <summary>Breite x Höhe der Videospuren einer Datei (D88 Nachzug, Kontext <c>size</c>/<c>partSize</c>).</summary>
    private static void Resize(MediaFile file, string size)
    {
        var wh = size.Split('x');
        foreach (var video in file.Streams.Where(s => s.Type == MediaStreamType.Video))
        {
            video.Width = int.Parse(wh[0], CultureInfo.InvariantCulture);
            video.Height = int.Parse(wh[1], CultureInfo.InvariantCulture);
        }
    }

    private static Dictionary<string, string> Describe(PlaybackDecision d, ShowPrefsChange? show, List<MediaStream> streams)
    {
        string Index(Guid? id) => id is { } value ? streams.FindIndex(s => s.Id == value).ToString(CultureInfo.InvariantCulture) : "-";
        string Bool(bool value) => value ? "1" : "0";
        string Text(object? value) => value switch
        {
            null => "-",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "-",
        };
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["mode"] = JsonNamingPolicy.CamelCase.ConvertName(d.Mode.ToString()),
            ["video"] = Index(d.VideoStreamId),
            ["audio"] = Index(d.AudioStreamId),
            ["sub"] = Index(d.SubtitleStreamId),
            ["burn"] = Bool(d.Burn),
            ["vcopy"] = Bool(d.VideoCopy),
            ["acopy"] = Bool(d.AudioCopy),
            ["achannels"] = Text(d.AudioChannels),
            ["acodec"] = Text(d.AudioCodec),
            ["vcodec"] = Text(d.VideoCodec),
            ["container"] = Text(d.Container),
            ["range"] = Text(d.VideoRange),
            ["res"] = Text(d.Resolution),
            ["bitrate"] = Text(d.MaxBitrate),
            ["reasons"] = d.Reasons.Count == 0 ? "-" : string.Join('|', d.Reasons),
            ["show"] = show is null ? "-" : $"{show.AudioLang ?? "-"}/{(show.SubtitleMode is { } m ? JsonNamingPolicy.CamelCase.ConvertName(m.ToString()) : "-")}"
                + (show.SubtitleLang is { } lang ? $"/{lang}" : string.Empty),
        };
    }

    private static Dictionary<string, string> Options(string text) => Pairs(text).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    private static IEnumerable<(string Key, string Value)> Pairs(string text) => text == "-"
        ? []
        : text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).Select(p => (p[0], p[1]));

    private static string? Empty(string value) => value.Length == 0 ? null : value;
}
