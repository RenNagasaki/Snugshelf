using System.Globalization;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;

namespace Snugshelf.Streaming.LiveTv.Schedule.Api;

/// <summary>A validation error with its camelCase field path.</summary>
public sealed record FieldError(string Field, string Text)
{
    public string Message => LiveTvFields.Message(Field, Text);
}

/// <summary>
/// The shape rules of a schedule <c>PUT</c> that need no database (work package "Channels", acceptance "Channel API
/// rules"): limits of 100 blocks and 100 entries per block, days, unique block starts per day, source fields per kind,
/// play mode fields, <c>MinRepeatDistance</c> 1 to 1000 for <c>Random</c> only, title lengths, one filler per role and
/// scope, and kept ids that belong to the channel. Returns the first error in document order.
/// </summary>
public static class ScheduleValidator
{
    public const int MaxBlocks = 100;

    public const int MaxEntriesPerBlock = 100;

    public const int MinCount = 1;

    public const int MaxCount = 100;

    public const int MinDurationMinutes = 5;

    public const int MaxDurationMinutes = 1440;

    public const int MinRepeatDistance = 1;

    public const int MaxRepeatDistance = 1000;

    /// <summary>Missing lists (omitted in JSON) as empty lists; a missing block or entry stays null and fails validation.</summary>
    public static ScheduleView Normalize(ScheduleView schedule)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        return schedule with
        {
            Fillers = schedule.Fillers ?? [],
            Blocks = [.. (schedule.Blocks ?? []).Select(b => b is null ? null! : b with
            {
                Days = b.Days ?? [],
                Entries = b.Entries ?? [],
                Fillers = b.Fillers ?? [],
            })],
        };
    }

    public static FieldError? Validate(ScheduleView schedule, IReadOnlySet<Guid> blockIds, IReadOnlySet<Guid> entryIds)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(blockIds);
        ArgumentNullException.ThrowIfNull(entryIds);
        var blocks = schedule.Blocks ?? [];
        if (blocks.Count > MaxBlocks)
            return new("blocks", $"At most {MaxBlocks} blocks.");
        if (Fillers("fillers", schedule.Fillers) is { } channelFillers)
            return channelFillers;

        var seenBlocks = new HashSet<Guid>();
        var seenEntries = new HashSet<Guid>();
        var starts = new Dictionary<(DayOfWeek, TimeOnly), int>();
        for (var b = 0; b < blocks.Count; b++)
        {
            var block = blocks[b];
            var path = Path("blocks", b);
            if (block is null)
                return new(path, "A block is required.");
            if (block.Id is { } blockId && (!blockIds.Contains(blockId) || !seenBlocks.Add(blockId)))
                return new(path + ".id", "Not a block of this channel, or listed twice.");
            if (block.Name is { Length: > ScheduleBlock.MaxNameLength })
                return new(path + ".name", $"At most {ScheduleBlock.MaxNameLength} characters.");
            var days = block.Days ?? [];
            if (days.Count == 0)
                return new(path + ".days", "At least one day.");
            if (days.Any(d => !Enum.IsDefined(d)) || days.Distinct().Count() != days.Count)
                return new(path + ".days", "Days must be valid and distinct.");
            foreach (var day in days)
            {
                if (!starts.TryAdd((day, block.StartLocal), b))
                    return new(path + ".startLocal", $"Another block starts at the same time on {day}.");
            }
            if (Fillers(path + ".fillers", block.Fillers) is { } blockFillers)
                return blockFillers;
            var entries = block.Entries ?? [];
            if (entries.Count > MaxEntriesPerBlock)
                return new(path + ".entries", $"At most {MaxEntriesPerBlock} entries per block.");
            for (var e = 0; e < entries.Count; e++)
            {
                var entryPath = Path(path + ".entries", e);
                if (entries[e] is not { } entry)
                    return new(entryPath, "An entry is required.");
                if (entry.Id is { } entryId && (!entryIds.Contains(entryId) || !seenEntries.Add(entryId)))
                    return new(entryPath + ".id", "Not an entry of this channel, or listed twice.");
                if (Entry(entryPath, entry) is { } error)
                    return error;
            }
        }
        return null;
    }

    private static FieldError? Entry(string path, ScheduleEntryView entry)
    {
        if (!Enum.IsDefined(entry.SourceKind))
            return new(path + ".sourceKind", "Unknown source kind.");
        if (entry.SourceKind == ScheduleSourceKind.Playlist)
        {
            if (entry.SourcePlaylistId is null)
                return new(path + ".sourcePlaylistId", "A playlist source needs sourcePlaylistId.");
            if (entry.SourceItemId is not null)
                return new(path + ".sourceItemId", "A playlist source has no sourceItemId.");
        }
        else
        {
            if (entry.SourceItemId is null)
                return new(path + ".sourceItemId", "This source needs sourceItemId.");
            if (entry.SourcePlaylistId is not null)
                return new(path + ".sourcePlaylistId", "Only a playlist source has sourcePlaylistId.");
        }
        if (!Enum.IsDefined(entry.Order))
            return new(path + ".order", "Unknown order.");
        if (!Enum.IsDefined(entry.PlayMode))
            return new(path + ".playMode", "Unknown play mode.");
        if (entry.PlayMode == SchedulePlayMode.Count)
        {
            if (entry.Count is not (>= MinCount and <= MaxCount))
                return new(path + ".count", $"Count mode needs count {MinCount} to {MaxCount}.");
        }
        else if (entry.Count is not null)
        {
            return new(path + ".count", "count is only allowed with play mode count.");
        }
        if (entry.PlayMode == SchedulePlayMode.Duration)
        {
            if (entry.DurationMinutes is not (>= MinDurationMinutes and <= MaxDurationMinutes))
                return new(path + ".durationMinutes", $"Duration mode needs durationMinutes {MinDurationMinutes} to {MaxDurationMinutes}.");
        }
        else if (entry.DurationMinutes is not null)
        {
            return new(path + ".durationMinutes", "durationMinutes is only allowed with play mode duration.");
        }
        if (entry.MinRepeatDistance is { } distance)
        {
            if (entry.Order != ScheduleOrder.Random)
                return new(path + ".minRepeatDistance", "minRepeatDistance is only allowed with order random.");
            if (distance is < MinRepeatDistance or > MaxRepeatDistance)
                return new(path + ".minRepeatDistance", $"minRepeatDistance must be {MinRepeatDistance} to {MaxRepeatDistance}.");
        }
        if (entry.CustomTitle is { Length: > ScheduleEntry.MaxCustomTitleLength })
            return new(path + ".customTitle", $"At most {ScheduleEntry.MaxCustomTitleLength} characters.");
        return null;
    }

    private static FieldError? Fillers(string path, IReadOnlyList<ChannelFillerView>? fillers)
    {
        var roles = new HashSet<FillerRole>();
        for (var f = 0; f < (fillers?.Count ?? 0); f++)
        {
            var filler = fillers![f];
            var fillerPath = Path(path, f);
            if (filler is null)
                return new(fillerPath, "A filler is required.");
            if (!Enum.IsDefined(filler.Role))
                return new(fillerPath + ".role", "Unknown role.");
            if (!roles.Add(filler.Role))
                return new(fillerPath + ".role", "One filler per role.");
        }
        return null;
    }

    public static string Path(string parent, int index) => string.Create(CultureInfo.InvariantCulture, $"{parent}[{index}]");
}
