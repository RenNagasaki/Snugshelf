using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Data.LiveTv;
using Snugshelf.Streaming.Ffmpeg;
using Snugshelf.Streaming.Subtitles;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>The channel columns a run needs: grid epoch, the rules of the program command and the logo.</summary>
public sealed record RunChannel(Guid Id, DateTimeOffset Epoch, ChannelRules Rules, string? LogoHash);

/// <summary>
/// The one direct item reader of live HLS (work package Scope 4, pre-registered in <c>ItemVisibilityTests</c>): the
/// programs of a channel over a time range as <see cref="ProgramSource"/>, independent of any viewer. The version is the
/// program's own or <see cref="MediaParts.DefaultVersion"/>; files, streams, size, range, sample aspect and the channel's
/// audio pins of the items (D143) come from the database in a fixed number of queries, then each file is probed once
/// (sample aspect, start time and length for the <c>ConcatList</c>). A program without item, with missing files or with a
/// file FFmpeg cannot open is a slate.
/// </summary>
public sealed partial class ChannelRunSources(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IPartSubtitles partSubtitles,
    ILogger<ChannelRunSources> logger)
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

    public async Task<RunChannel?> ChannelAsync(Guid channelId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var channel = await db.Channels.AsNoTracking().SingleOrDefaultAsync(c => c.Id == channelId, cancellationToken).ConfigureAwait(false);
        return channel is null ? null : new RunChannel(channel.Id, channel.Epoch, ChannelRules.Of(channel), channel.LogoHash);
    }

    /// <summary>The item of each program row that still exists (<c>null</c> once purged); a removed row is missing from the answer.</summary>
    public async Task<IReadOnlyDictionary<long, Guid?>> ItemsAsync(IReadOnlyCollection<long> programIds, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.ChannelPrograms.AsNoTracking().Where(p => programIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.ItemId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The program covering <paramref name="at"/>, else the first one starting after it; <c>null</c> when none is materialized.</summary>
    public async Task<ProgramSource?> ProgramFromAsync(Guid channelId, DateTimeOffset at, ChannelRules rules, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await db.ChannelPrograms.AsNoTracking().Where(p => p.ChannelId == channelId && p.EndsAt > at)
            .OrderBy(p => p.StartsAt).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (row is null)
            return null;
        var sources = await SourcesAsync(db, channelId, [row], rules, cancellationToken).ConfigureAwait(false);
        return sources[0];
    }

    /// <summary>
    /// Every program overlapping [<paramref name="from"/>, <paramref name="to"/>) by start, in four queries (the pin read takes one
    /// more per further 500 items) plus one probe per file.
    /// </summary>
    public async Task<IReadOnlyList<ProgramSource>> ProgramsAsync(Guid channelId, DateTimeOffset from, DateTimeOffset to, ChannelRules rules,
        CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await db.ChannelPrograms.AsNoTracking().Where(p => p.ChannelId == channelId && p.EndsAt > from && p.StartsAt < to)
            .OrderBy(p => p.StartsAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        return await SourcesAsync(db, channelId, rows, rules, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<ProgramSource>> SourcesAsync(SnugshelfDbContext db, Guid channelId, IReadOnlyList<ChannelProgram> rows,
        ChannelRules rules, CancellationToken cancellationToken)
    {
        var itemIds = rows.Where(r => r.ItemId is not null).Select(r => r.ItemId!.Value).Distinct().ToList();
        var items = await db.Items.AsNoTracking().Where(i => itemIds.Contains(i.Id)).Select(i => i.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var versions = await db.MediaVersions.AsNoTracking().Include(v => v.Files).ThenInclude(f => f.Streams)
            .Where(v => items.Contains(v.ItemId) && v.RemovedAt == null).ToListAsync(cancellationToken).ConfigureAwait(false);
        var byItem = versions.ToLookup(v => v.ItemId);
        var pins = await ChannelAudioPinRows.ForItemsAsync(db, channelId, items, cancellationToken).ConfigureAwait(false);
        var result = new List<ProgramSource>(rows.Count);
        foreach (var row in rows)
        {
            var version = row.ItemId is not { } itemId ? null
                : row.MediaVersionId is { } versionId ? byItem[itemId].FirstOrDefault(v => v.Id == versionId)
                : MediaParts.DefaultVersion(byItem[itemId]);
            var pin = row.ItemId is { } pinned ? pins.GetValueOrDefault(pinned) : null;
            result.Add(await SourceAsync(row, version, pin, rules, cancellationToken).ConfigureAwait(false));
        }
        return result;
    }

    private async Task<ProgramSource> SourceAsync(ChannelProgram row, MediaVersion? version, AudioPinRef? pin, ChannelRules rules,
        CancellationToken cancellationToken)
    {
        var slate = ProgramSource.Slate(row.Id, row.Role, row.StartsAt, row.EndsAt);
        if (version is null || !MediaParts.Playable(version) || MediaParts.Primary(version) is not { } primary)
            return slate;
        var multiPart = MediaParts.IsMultiPart(version);
        IReadOnlyList<MediaFile> files = multiPart ? MediaParts.Ordered(version) : [primary];
        if (files.Any(f => !File.Exists(f.Path)))
            return slate;

        var parts = new List<ProgramPart>(files.Count);
        string? sampleAspect = null;
        var video = primary.Streams.Where(s => s.Type == MediaStreamType.Video && s.ExternalPath is null).MinBy(s => s.Index);
        foreach (var file in files)
        {
            if (await ProbeAsync(file.Path, video?.Index, cancellationToken).ConfigureAwait(false) is not { } probe)
            {
                LogUnreadable(logger, row.Id);
                return slate;
            }
            if (file == primary)
                sampleAspect = probe.SampleAspect;
            parts.Add(new ProgramPart(file.Path, probe.Duration > 0 ? probe.Duration : file.Runtime?.TotalSeconds ?? 0, probe.StartTime));
        }

        var audio = ChannelAudioRule.Streams(version).Select(s => new ProgramAudio(s.Index, s.Language, s.IsDefault, s.Title, s.Channels)).ToList();
        var subtitleStreams = primary.Streams.Where(s => s.Type == MediaStreamType.Subtitle).OrderBy(s => s.Index).ToList();
        var subtitles = subtitleStreams.Select(s => Subtitle(s, version, multiPart)).ToList();
        var chosen = ChannelTracks.Subtitle(subtitles, rules.SubtitleRule, rules.SubtitleLanguage, ChannelTracks.Audio(audio, pin, rules.AudioLanguage));
        if (multiPart && chosen is { Image: false, External: false })
        {
            // libass reads no concat list: an embedded text subtitle of a multi-part version burns from the merged WebVTT file.
            var stream = subtitleStreams.First(s => s.Index == chosen.Index);
            var merged = await partSubtitles.GetAsync(stream.Id, PartSubtitles.PartsOf(version, stream), cancellationToken).ConfigureAwait(false);
            var at = subtitles.IndexOf(chosen);
            if (merged.Path is { } vtt)
                subtitles[at] = chosen with { ExternalPath = vtt };
            else
                subtitles.RemoveAt(at);
        }
        var programVideo = video is null ? null : new ProgramVideo(video.Index, video.Width ?? version.Width, video.Height ?? version.Height, sampleAspect,
            version.VideoRange?.ToLowerInvariant());
        return new ProgramSource(row.Id, row.Role, row.StartsAt, row.EndsAt, TimeSpan.FromTicks(row.InPointTicks), parts, programVideo, audio, subtitles, pin);
    }

    private static ProgramSubtitle Subtitle(MediaStream stream, MediaVersion version, bool multiPart)
    {
        var image = SubtitleFormats.IsImage(MediaCodecNames.FromProbe(MediaStreamType.Subtitle, stream.Codec));
        IReadOnlyList<string>? partPaths = null;
        if (multiPart && image && stream.ExternalPath is not null)
        {
            var counterparts = MediaParts.Ordered(version).Select(p => MediaParts.Counterpart(stream, p)).ToList();
            if (counterparts.All(c => c is { ExternalPath: { } path } && File.Exists(path) && c.ExternalStreamIndex == stream.ExternalStreamIndex))
                partPaths = [.. counterparts.Select(c => c!.ExternalPath!)];
        }
        return new ProgramSubtitle(stream.Index, stream.Language, stream.IsForced, stream.IsDefault, image, stream.ExternalPath,
            stream.ExternalPath is null ? null : stream.ExternalStreamIndex, partPaths);
    }

    private static async Task<FileProbe?> ProbeAsync(string path, int? videoIndex, CancellationToken cancellationToken)
    {
        if (FfmpegTools.Ffprobe is not { } ffprobe)
            return null;
        var result = await FfmpegTools.RunAsync(ffprobe, ["-v", "error", "-show_entries", "format=start_time,duration:stream=index,sample_aspect_ratio",
            "-of", "json", path], ProbeTimeout, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0 || result.TimedOut)
            return null;
        try
        {
            using var json = JsonDocument.Parse(result.Output);
            var root = json.RootElement;
            var format = root.TryGetProperty("format", out var f) ? f : default;
            string? sar = null;
            if (videoIndex is { } index && root.TryGetProperty("streams", out var streams))
            {
                foreach (var stream in streams.EnumerateArray())
                {
                    if (stream.TryGetProperty("index", out var i) && i.GetInt32() == index && stream.TryGetProperty("sample_aspect_ratio", out var s))
                        sar = s.GetString();
                }
            }
            return new FileProbe(Number(format, "start_time"), Number(format, "duration"), sar is "0:1" or "N/A" ? null : sar);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static double Number(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
        && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : 0;

    private sealed record FileProbe(double StartTime, double Duration, string? SampleAspect);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live program {ProgramId} plays the slate: a file of its version cannot be opened")]
    private static partial void LogUnreadable(ILogger logger, long programId);
}
