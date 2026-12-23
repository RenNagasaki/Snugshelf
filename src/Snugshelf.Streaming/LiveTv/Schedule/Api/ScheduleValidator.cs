using System.Globalization;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Problems;

namespace Snugshelf.Streaming.LiveTv.Schedule.Api;

/// <summary>A validation error with its camelCase field path, its English text and its server text (D173).</summary>
public sealed record FieldError(string Field, string Text, ProblemText Problem)
{
    public string Message => LiveTvFields.Message(Field, Text);

    /// <summary>The 400 of this error: <c>field</c> and <c>errors</c> name the field, the field's text is the <c>detail</c>.</summary>
    public LiveTvResult<T> Fail<T>(string code) => LiveTvFields.Fail<T>(400, code, Field, Text, Problem);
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
            return new("blocks", $"At most {MaxBlocks} blocks.", ProblemText.Of("problems.schedule.invalid.too_many_blocks", ("max", MaxBlocks)));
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
                return new(path, "A block is required.", ProblemText.Of("problems.schedule.invalid.block_required"));
            if (block.Id is { } blockId && (!blockIds.Contains(blockId) || !seenBlocks.Add(blockId)))
                return new(path + ".id", "Not a block of this channel, or listed twice.", ProblemText.Of("problems.schedule.invalid.block_unknown"));
            if (block.Name is { Length: > ScheduleBlock.MaxNameLength })
                return new(path + ".name", $"At most {ScheduleBlock.MaxNameLength} characters.", TooLong(ScheduleBlock.MaxNameLength));
            var days = block.Days ?? [];
            if (days.Count == 0)
                return new(path + ".days", "At least one day.", ProblemText.Of("problems.schedule.invalid.days_required"));
            if (days.Any(d => !Enum.IsDefined(d)) || days.Distinct().Count() != days.Count)
                return new(path + ".days", "Days must be valid and distinct.", ProblemText.Of("problems.schedule.invalid.days_invalid"));
            foreach (var day in days)
            {
                if (!starts.TryAdd((day, block.StartLocal), b))
                    return new(path + ".startLocal", $"Another block starts at the same time on {day}.", ProblemText.Of("problems.schedule.invalid.start_taken"));
            }
            if (Fillers(path + ".fillers", block.Fillers) is { } blockFillers)
                return blockFillers;
            var entries = block.Entries ?? [];
            if (entries.Count > MaxEntriesPerBlock)
                return new(path + ".entries", $"At most {MaxEntriesPerBlock} entries per block.",
                    ProblemText.Of("problems.schedule.invalid.too_many_entries", ("max", MaxEntriesPerBlock)));
            for (var e = 0; e < entries.Count; e++)
            {
                var entryPath = Path(path + ".entries", e);
                if (entries[e] is not { } entry)
                    return new(entryPath, "An entry is required.", ProblemText.Of("problems.schedule.invalid.entry_required"));
                if (entry.Id is { } entryId && (!entryIds.Contains(entryId) || !seenEntries.Add(entryId)))
                    return new(entryPath + ".id", "Not an entry of this channel, or listed twice.", ProblemText.Of("problems.schedule.invalid.entry_unknown"));
                if (Entry(entryPath, entry) is { } error)
                    return error;
            }
        }
        return null;
    }

    private static FieldError? Entry(string path, ScheduleEntryView entry)
    {
        if (!Enum.IsDefined(entry.SourceKind))
            return new(path + ".sourceKind", "Unknown source kind.", UnknownChoice);
        if (entry.SourceKind == ScheduleSourceKind.Playlist)
        {
            if (entry.SourcePlaylistId is null)
                return new(path + ".sourcePlaylistId", "A playlist source needs sourcePlaylistId.", ProblemText.Of("problems.schedule.invalid.playlist_required"));
            if (entry.SourceItemId is not null)
                return new(path + ".sourceItemId", "A playlist source has no sourceItemId.", ProblemText.Of("problems.schedule.invalid.playlist_no_item"));
        }
        else
        {
            if (entry.SourceItemId is null)
                return new(path + ".sourceItemId", "This source needs sourceItemId.", ProblemText.Of("problems.schedule.invalid.item_required"));
            if (entry.SourcePlaylistId is not null)
                return new(path + ".sourcePlaylistId", "Only a playlist source has sourcePlaylistId.", ProblemText.Of("problems.schedule.invalid.item_no_playlist"));
        }
        if (!Enum.IsDefined(entry.Order))
            return new(path + ".order", "Unknown order.", UnknownChoice);
        if (!Enum.IsDefined(entry.PlayMode))
            return new(path + ".playMode", "Unknown play mode.", UnknownChoice);
        if (entry.PlayMode == SchedulePlayMode.Count)
        {
            if (entry.Count is not (>= MinCount and <= MaxCount))
                return new(path + ".count", $"Count mode needs count {MinCount} to {MaxCount}.",
                    ProblemText.Of("problems.schedule.invalid.count_range", ("min", MinCount), ("max", MaxCount)));
        }
        else if (entry.Count is not null)
        {
            return new(path + ".count", "count is only allowed with play mode count.", ProblemText.Of("problems.schedule.invalid.count_not_allowed"));
        }
        if (entry.PlayMode == SchedulePlayMode.Duration)
        {
            if (entry.DurationMinutes is not (>= MinDurationMinutes and <= MaxDurationMinutes))
                return new(path + ".durationMinutes", $"Duration mode needs durationMinutes {MinDurationMinutes} to {MaxDurationMinutes}.",
                    ProblemText.Of("problems.schedule.invalid.duration_range", ("min", MinDurationMinutes), ("max", MaxDurationMinutes)));
        }
        else if (entry.DurationMinutes is not null)
        {
            return new(path + ".durationMinutes", "durationMinutes is only allowed with play mode duration.",
                ProblemText.Of("problems.schedule.invalid.duration_not_allowed"));
        }
        if (entry.MinRepeatDistance is { } distance)
        {
            if (entry.Order != ScheduleOrder.Random)
                return new(path + ".minRepeatDistance", "minRepeatDistance is only allowed with order random.",
                    ProblemText.Of("problems.schedule.invalid.repeat_distance_not_allowed"));
            if (distance is < MinRepeatDistance or > MaxRepeatDistance)
                return new(path + ".minRepeatDistance", $"minRepeatDistance must be {MinRepeatDistance} to {MaxRepeatDistance}.",
                    ProblemText.Of("problems.schedule.invalid.repeat_distance_range", ("min", MinRepeatDistance), ("max", MaxRepeatDistance)));
        }
        if (entry.CustomTitle is { Length: > ScheduleEntry.MaxCustomTitleLength })
            return new(path + ".customTitle", $"At most {ScheduleEntry.MaxCustomTitleLength} characters.", TooLong(ScheduleEntry.MaxCustomTitleLength));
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
                return new(fillerPath, "A filler is required.", ProblemText.Of("problems.schedule.invalid.filler_required"));
            if (!Enum.IsDefined(filler.Role))
                return new(fillerPath + ".role", "Unknown role.", UnknownChoice);
            if (!roles.Add(filler.Role))
                return new(fillerPath + ".role", "One filler per role.", ProblemText.Of("problems.schedule.invalid.filler_role_taken"));
        }
        return null;
    }

    private static ProblemText UnknownChoice => ProblemText.Of("problems.schedule.invalid.unknown_choice");

    private static ProblemText TooLong(int max) => ProblemText.Of("problems.schedule.invalid.too_long", ("max", max));

    public static string Path(string parent, int index) => string.Create(CultureInfo.InvariantCulture, $"{parent}[{index}]");
}
