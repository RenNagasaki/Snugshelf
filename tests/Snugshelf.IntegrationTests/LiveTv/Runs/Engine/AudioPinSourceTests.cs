using Snugshelf.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.LiveTv.Schedule;
using Snugshelf.IntegrationTests.Playback.Transcode;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Streaming.LiveTv.Runs;
using Snugshelf.Streaming.Subtitles;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Engine;

/// <summary>
/// <see cref="ChannelRunSources"/> with channel audio pins (D143): the pins of a range come in one extra query, each program
/// carries its item's pin, and the subtitle chosen for the merged WebVTT of a multi-part version follows the pinned audio,
/// so <see cref="ProgramCommand.Build"/> picks the same pair. Generated files with real FFmpeg, both providers.
/// </summary>
[Collection(typeof(TranscodeCollection))]
public sealed class AudioPinSourceTests(PostgresFixture postgres)
{
    private static readonly LiveTvProfile Profile = new() { Key = "test", Width = 320, Height = 180, Fps = 25, VideoBitrate = 600_000 };

    private static readonly ProgramEncoder Encoder = new("libx264", new HashSet<string> { "subtitles" }, Threads: 1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_range_read_takes_one_query_more_for_the_pins_and_each_program_carries_its_items_pin(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        var pinned = await rig.AddMediaAsync("Pinned", new LiveMediaSpec(8, AudioLanguages: ["ger", "ger"]));
        var plain = await rig.AddMediaAsync("Plain", new LiveMediaSpec(8, AudioLanguages: ["ger", "ger"]));
        await rig.ReplaceProgramsAsync([
            (pinned, 6, 0, ProgramRole.Content), (null, 3, 0, ProgramRole.Fallback), (plain, 6, 0, ProgramRole.Content), (pinned, 6, 0, ProgramRole.Content),
        ]);
        await rig.PinAudioAsync(pinned, 2);
        var counter = new ScheduleQueryCounter();
        var sources = new ChannelRunSources(counter.Contexts(rig.Host.Database), rig.Host.Service<IPartSubtitles>(), NullLogger<ChannelRunSources>.Instance);
        var rules = (await sources.ChannelAsync(rig.ChannelId, Ct))!.Rules;

        IReadOnlyList<ProgramSource> read = [];
        var queries = await counter.CountAsync(async () => read = await sources.ProgramsAsync(rig.ChannelId, rig.At(0), rig.At(21), rules, Ct));
        var first = await sources.ProgramFromAsync(rig.ChannelId, rig.At(1), rules, Ct);

        var pin = new AudioPinRef(2, PlaybackLanguages.Normalize("ger"), null, 2);
        Assert.Equal(4, queries);
        Assert.Equal(new AudioPinRef?[] { pin, null, null, pin }, read.Select(s => s.AudioPin));
        Assert.Equal(new int?[] { 2, null, 1, 2 }, read.Select(s => ChannelTracks.Audio(s.Audio, s.AudioPin, rules.AudioLanguage)?.Index));
        Assert.Equal(pin, first?.AudioPin);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_pin_on_the_second_audio_of_a_multi_part_version_burns_the_merged_forced_subtitle_of_its_language(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        var (media, files) = await rig.AddPartsAsync("Parts", new LiveMediaSpec(6, Pattern: "color=c=black", AudioLanguages: ["eng", "ger"], Cues: [(1, 3)],
            SubtitleLanguages: ["eng", "ger"]), parts: 2);
        var germanForced = await MarkSubtitlesForcedAsync(rig, files, "ger");
        await rig.ReplaceProgramsAsync([(media, 12, 0, ProgramRole.Content)]);
        await rig.EditChannelAsync(c => (c.AudioLanguage, c.SubtitleRule) = ("eng", ChannelSubtitleRule.Forced));
        var sources = rig.Host.Service<ChannelRunSources>();
        var rules = (await sources.ChannelAsync(rig.ChannelId, Ct))!.Rules;

        var byRule = Assert.Single(await sources.ProgramsAsync(rig.ChannelId, rig.At(0), rig.At(12), rules, Ct));
        await rig.PinAudioAsync(media, 2);
        var byPin = Assert.Single(await sources.ProgramsAsync(rig.ChannelId, rig.At(0), rig.At(12), rules, Ct));

        var ruleCommand = Build(rig, byRule, rules);
        var pinCommand = Build(rig, byPin, rules);
        Assert.Equal((1, 3), (ruleCommand.Audio?.Index, ruleCommand.Subtitle?.Index));
        Assert.Equal((2, 4), (pinCommand.Audio?.Index, pinCommand.Subtitle?.Index));
        Assert.Equal($"parts-{germanForced:N}-", Path.GetFileName(pinCommand.Subtitle!.ExternalPath)![..(6 + 32 + 1)]);
        Assert.EndsWith(".vtt", pinCommand.Subtitle.ExternalPath, StringComparison.Ordinal);
        Assert.True(File.Exists(pinCommand.Subtitle.ExternalPath));
    }

    private static ProgramCommandResult Build(LiveRunRig rig, ProgramSource source, ChannelRules rules) =>
        ProgramCommand.Build(source, rules, Profile, new LiveTvSettings(), Encoder, new SegmentGrid(rig.Epoch, 6), rig.At(1), null,
            Path.Combine(rig.Host.Database.Root, "out"));

    /// <summary>Flags every subtitle row of the parts forced; returns the id of part 1's track in <paramref name="language"/>.</summary>
    private static async Task<Guid> MarkSubtitlesForcedAsync(LiveRunRig rig, IReadOnlyList<MediaFile> files, string language)
    {
        var fileIds = files.Select(f => f.Id).ToList();
        await using var db = await rig.Host.DbAsync(Ct);
        await db.MediaStreams.Where(s => fileIds.Contains(s.MediaFileId) && s.Type == MediaStreamType.Subtitle)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.IsForced, true), Ct);
        return await db.MediaStreams.Where(s => s.MediaFileId == files[0].Id && s.Type == MediaStreamType.Subtitle && s.Language == language)
            .Select(s => s.Id).SingleAsync(Ct);
    }
}
