using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Scheduling;
using Snugshelf.Data;
using Snugshelf.Streaming.LiveTv.Schedule.Audience;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;

namespace Snugshelf.Streaming.LiveTv.Schedule;

/// <summary>Counters of one <c>channel-schedule</c> run (<see cref="Counters"/> goes into <c>Job.Result</c>).</summary>
public sealed record ChannelScheduleOutcome(long Programs, long Dropped, long Skipped, bool Capped, bool Vanished, bool OwnerMissing)
{
    public const string ProgramsCounter = "livetv.programs";

    public const string DroppedCounter = "livetv.dropped";

    public const string VanishedCounter = "livetv.vanished";

    public const string SkippedCounter = EngineCounters.Skipped;

    public const string CappedCounter = EngineCounters.Capped;

    public const string OwnerMissingCounter = "livetv.ownerMissing";

    public static ChannelScheduleOutcome ChannelVanished { get; } = new(0, 0, 0, false, true, false);

    public static ChannelScheduleOutcome NoOwner { get; } = new(0, 0, 0, false, false, true);

    public IReadOnlyDictionary<string, long> Counters => new Dictionary<string, long>
    {
        [ProgramsCounter] = Programs,
        [DroppedCounter] = Dropped,
        [VanishedCounter] = Vanished ? 1 : 0,
        [SkippedCounter] = Skipped,
        [CappedCounter] = Capped ? 1 : 0,
        [OwnerMissingCounter] = OwnerMissing ? 1 : 0,
    };
}

/// <summary>
/// What a run removes before it inserts: every program starting after <see cref="DeleteAfter"/>, the program
/// <see cref="RemoveId"/> (an item-less fallback cut at its own start) and the item-less fallback <see cref="ShortenId"/>
/// cut at <see cref="ShortenTo"/>.
/// </summary>
public sealed record ProgramCut(DateTimeOffset? DeleteAfter, long? RemoveId, long? ShortenId, DateTimeOffset? ShortenTo)
{
    public static ProgramCut None { get; } = new(null, null, null, null);
}

/// <summary>
/// The loaded state of one run. <see cref="Ended"/> is set when the run ends without writes (channel vanished, owner
/// without a viewer); <see cref="Input"/> is null for <see cref="ChannelScheduleOperation.Recompute"/>.
/// </summary>
public sealed record ChannelScheduleLoad(
    Guid ChannelId,
    ChannelScheduleOperation Operation,
    DateTimeOffset Now,
    ChannelScheduleOutcome? Ended,
    ChannelAudience? Before,
    IReadOnlyList<ChannelLibraryRef> LibrariesBefore,
    ChannelRating? Rating,
    long Skipped,
    IReadOnlyList<Guid> EntryIds,
    EngineInput? Input,
    ProgramCut Cut)
{
    public static ChannelScheduleLoad End(Guid channelId, ChannelScheduleOperation operation, DateTimeOffset now, ChannelScheduleOutcome outcome) =>
        new(channelId, operation, now, outcome, null, [], null, 0, [], null, ProgramCut.None);
}

/// <summary>A loaded run with the engine's result (null for <see cref="ChannelScheduleOperation.Recompute"/>).</summary>
public sealed record ChannelSchedulePlan(ChannelScheduleLoad Load, EngineOutput? Output);

/// <summary>
/// <see cref="IChannelSchedule"/> (work package "Materialization, rating and job"), called by the <c>channel-schedule</c>
/// handler under <c>channel:{id}</c>. Three steps: <see cref="LoadAsync"/> reads channel, owner viewer, schedule, positions,
/// fillers, the kept programs for <see cref="ResumeState"/> and the sources and clips through
/// <see cref="ChannelRatingCalculator"/> (queries bounded by entity type and chunk, not by item count); <see cref="Build"/>
/// runs the pure engine; <see cref="PersistAsync"/> deletes dropped programs, inserts the new ones, writes positions and the
/// rating in one transaction and publishes the <c>channel</c> event after the commit. Besides the rating calculator the
/// only Live TV class that reads <c>db.Items</c> (through the calculator's queries).
/// </summary>
/// <remarks>
/// <c>RebuildFrom(at)</c> works at <c>max(at, now)</c> floored to whole ms: everything up to the end of the program running
/// there stays, except a running item-less fallback, which is cut there (deleted when no length remains); positions are
/// rewound by the units whose first content program is dropped. <c>Reset</c> drops every position and rebuilds from now. A
/// channel without any program starts at its epoch (or now, when the epoch has passed); a timeline that ended in the past
/// restarts at now. Every run ends at <c>now + LiveTv:HorizonHours</c> or at the program cap.
/// </remarks>
public sealed partial class ChannelScheduleBuilder(
    IDbContextFactory<SnugshelfDbContext> contexts,
    ScheduleEngine engine,
    IItemVisibilityCache visibility,
    ChannelAudienceLoader audiences,
    ChannelEvents events,
    SnugshelfSettings settings,
    IItemKinds kinds,
    TimeProvider time,
    ILogger<ChannelScheduleBuilder> logger) : IChannelSchedule
{
    /// <summary>A run that inserts programs starting earlier than this after now publishes <c>programs</c>.</summary>
    public static readonly TimeSpan ProgramsEventWindow = TimeSpan.FromHours(24);

    private const int ChunkSize = 500;

    public Task ExtendAsync(Guid channelId, CancellationToken cancellationToken) =>
        RunAsync(channelId, ChannelScheduleOperation.Extend, null, cancellationToken);

    public Task RebuildFromAsync(Guid channelId, DateTimeOffset at, CancellationToken cancellationToken) =>
        RunAsync(channelId, ChannelScheduleOperation.RebuildFrom, at, cancellationToken);

    public Task ResetAsync(Guid channelId, CancellationToken cancellationToken) =>
        RunAsync(channelId, ChannelScheduleOperation.Reset, null, cancellationToken);

    public Task RecomputeAsync(Guid channelId, CancellationToken cancellationToken) =>
        RunAsync(channelId, ChannelScheduleOperation.Recompute, null, cancellationToken);

    /// <summary>One operation; <paramref name="at"/> only counts for <see cref="ChannelScheduleOperation.RebuildFrom"/>.</summary>
    public async Task<ChannelScheduleOutcome> RunAsync(Guid channelId, ChannelScheduleOperation operation, DateTimeOffset? at,
        CancellationToken cancellationToken)
    {
        var load = await LoadAsync(channelId, operation, at, cancellationToken).ConfigureAwait(false);
        if (load.Ended is { } ended)
            return ended;
        return await PersistAsync(Build(load), cancellationToken).ConfigureAwait(false);
    }

    public async Task<ChannelScheduleLoad> LoadAsync(Guid channelId, ChannelScheduleOperation operation, DateTimeOffset? at,
        CancellationToken cancellationToken)
    {
        var now = EngineTime.Floor(time.GetUtcNow());
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await audiences.LoadChannelAsync(db, channelId, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            LogVanished(logger, channelId);
            return ChannelScheduleLoad.End(channelId, operation, now, ChannelScheduleOutcome.ChannelVanished);
        }
        var channel = row.Channel;
        var owner = await OwnerViewerAsync(db, channel.OwnerUserId, cancellationToken).ConfigureAwait(false);
        if (owner is null)
        {
            LogOwnerMissing(logger, channelId, channel.OwnerUserId);
            return ChannelScheduleLoad.End(channelId, operation, now, ChannelScheduleOutcome.NoOwner);
        }

        var blocks = await db.ScheduleBlocks.AsNoTracking().Where(b => b.ChannelId == channelId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var entries = await db.ScheduleEntries.AsNoTracking()
            .Where(e => db.ScheduleBlocks.Any(b => b.Id == e.BlockId && b.ChannelId == channelId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var fillers = await db.ChannelFillers.AsNoTracking().Where(f => f.ChannelId == channelId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var presets = await db.FillerPresets.AsNoTracking()
            .Where(p => db.ChannelFillers.Any(f => f.FillerPresetId == p.Id && f.ChannelId == channelId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var librariesBefore = await db.ChannelLibraries.AsNoTracking().Where(l => l.ChannelId == channelId)
            .Select(l => new ChannelLibraryRef(l.LibraryId, l.IsClipLibrary))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var sources = await ChannelRatingCalculator.SourceItemsAsync(db, kinds, owner, entries, cancellationToken).ConfigureAwait(false);
        var clips = await ChannelRatingCalculator.ClipsAsync(db, kinds, owner, presets, cancellationToken).ConfigureAwait(false);
        var rating = ChannelRatingCalculator.Rate(sources, clips);
        var entryIds = entries.Select(e => e.Id).Order().ToList();
        var skipped = sources.Skipped + clips.Skipped;
        if (operation == ChannelScheduleOperation.Recompute)
            return new ChannelScheduleLoad(channelId, operation, now, null, row.Audience, librariesBefore, rating, skipped, entryIds, null, ProgramCut.None);

        var engineChannel = new EngineChannel(channel.Seed, Zone(channel.TimeZone), channel.RoundStartMinutes, EngineTime.Floor(channel.Epoch));
        var engineBlocks = blocks.OrderBy(b => b.Index).Select(b => new EngineBlock(b.Id, b.Index, b.Days, b.StartLocal)).ToList();
        var engineEntries = entries.OrderBy(e => e.BlockId).ThenBy(e => e.Index).Select(e => new EngineEntry(e.Id, e.BlockId, e.Index, e.SourceKind,
            e.Order, e.PlayMode, e.Count, e.DurationMinutes, e.FixedStartLocal, e.MinRepeatDistance, e.CustomTitle, e.KeepMultiPartTogether)).ToList();
        var presetsById = presets.ToDictionary(p => p.Id);
        var rules = fillers.Where(f => presetsById.ContainsKey(f.FillerPresetId)).OrderBy(f => f.Role)
            .Select(f => (f.BlockId, Rule: Rule(f, presetsById[f.FillerPresetId], clips))).ToList();
        var channelFillers = rules.Where(r => r.BlockId is null).Select(r => r.Rule).ToList();
        var blockFillers = rules.Where(r => r.BlockId is not null).GroupBy(r => r.BlockId!.Value)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<FillerRule>)[.. g.Select(r => r.Rule)]);
        var positions = operation == ChannelScheduleOperation.Reset
            ? new Dictionary<Guid, EntryPosition>()
            : await PositionsAsync(db, entryIds, cancellationToken).ConfigureAwait(false);

        DateTimeOffset? point = operation switch
        {
            ChannelScheduleOperation.RebuildFrom => EngineTime.Floor(at is { } requested && requested > now ? requested : now),
            ChannelScheduleOperation.Reset => now,
            _ => null,
        };
        var (last, cut) = await KeptEndAsync(db, channelId, point, cancellationToken).ConfigureAwait(false);
        var resume = await ResumeAsync(db, channelId, engineChannel, engineBlocks, entries, sources, last, now, cancellationToken)
            .ConfigureAwait(false);
        var input = new EngineInput(engineChannel, engineBlocks, engineEntries, sources.ByEntry, positions, channelFillers, blockFillers, resume,
            now.AddHours(settings.LiveTv.HorizonHours), EngineInput.ProductionMaxPrograms);
        if (operation == ChannelScheduleOperation.RebuildFrom && cut.DeleteAfter is { } after)
        {
            var dropped = await db.ChannelPrograms.AsNoTracking()
                .Where(p => p.ChannelId == channelId && p.StartsAt > after && p.Role == ProgramRole.Content && p.InPointTicks == 0 && p.EntryId != null)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (dropped.Count > 0)
                input = input with { Positions = ScheduleEngine.Rewind(input, ScheduleEngine.LostUnits(input, dropped.Select(ToEngine))) };
        }
        return new ChannelScheduleLoad(channelId, operation, now, null, row.Audience, librariesBefore, rating, skipped, entryIds, input, cut);
    }

    public ChannelSchedulePlan Build(ChannelScheduleLoad load)
    {
        ArgumentNullException.ThrowIfNull(load);
        return new ChannelSchedulePlan(load, load.Input is null || load.Ended is not null ? null : engine.Build(load.Input));
    }

    public async Task<ChannelScheduleOutcome> PersistAsync(ChannelSchedulePlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var load = plan.Load;
        if (load.Ended is { } ended)
            return ended;
        var channelId = load.ChannelId;
        long dropped = 0;
        List<ChannelProgram> inserted = [];
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            if (plan.Output is not null)
                dropped = await CutAsync(db, channelId, load.Cut, cancellationToken).ConfigureAwait(false);
            if (!await ChannelRatingCalculator.ApplyAsync(db, channelId, load.Rating!, cancellationToken).ConfigureAwait(false))
            {
                LogVanished(logger, channelId);
                return ChannelScheduleOutcome.ChannelVanished;
            }
            if (plan.Output is { } output)
            {
                inserted = [.. output.Programs.Select(p => ToRow(channelId, p))];
                db.ChannelPrograms.AddRange(inserted);
                await WritePositionsAsync(db, load, output.Positions, cancellationToken).ConfigureAwait(false);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            if (await ExistsAsync(channelId, cancellationToken).ConfigureAwait(false))
                throw;
            LogVanished(logger, channelId);
            return ChannelScheduleOutcome.ChannelVanished;
        }

        var after = await audiences.LoadAsync(db, channelId, cancellationToken).ConfigureAwait(false);
        if (after is not null)
        {
            if (RatingChanged(load, after))
                events.Updated(channelId, load.Before!, after);
            var soon = load.Now + ProgramsEventWindow;
            if (dropped > 0 || load.Cut.ShortenId is not null || inserted.Any(p => p.StartsAt < soon))
                events.Programs(channelId, after);
        }

        var engineSkipped = plan.Output?.Counters.GetValueOrDefault(EngineCounters.Skipped) ?? 0;
        var capped = plan.Output?.Counters.GetValueOrDefault(EngineCounters.Capped) > 0;
        var outcome = new ChannelScheduleOutcome(inserted.Count, dropped, load.Skipped + engineSkipped, capped, false, false);
        if (outcome.Skipped > 0)
            LogSkipped(logger, channelId, outcome.Skipped);
        if (capped)
            LogCapped(logger, channelId, inserted.Count);
        return outcome;
    }

    /// <summary>The owner's viewer; null for a missing or disabled owner (the run ends without writes).</summary>
    private async Task<ItemViewer?> OwnerViewerAsync(SnugshelfDbContext db, Guid ownerId, CancellationToken cancellationToken)
    {
        var active = await db.Users.AsNoTracking().AnyAsync(u => u.Id == ownerId && !u.Disabled, cancellationToken).ConfigureAwait(false);
        return active ? await visibility.GetViewerAsync(ownerId, cancellationToken).ConfigureAwait(false) : null;
    }

    private static TimeZoneInfo Zone(string timeZone) => CronPlan.ResolveZone(timeZone, null, new List<string>()) ?? TimeZoneInfo.Utc;

    private static FillerRule Rule(ChannelFiller filler, FillerPreset preset, ChannelClips clips) =>
        new(filler.Role, preset.Id, preset.Condition, preset.MidRollMode, preset.IntervalMinutes, preset.MinSpacingMinutes, preset.ClipCount,
            preset.Order, clips.ByPreset.TryGetValue(preset.Id, out var found) ? found : []);

    private static async Task<Dictionary<Guid, EntryPosition>> PositionsAsync(SnugshelfDbContext db, IReadOnlyList<Guid> entryIds,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, EntryPosition>();
        foreach (var chunk in entryIds.Chunk(ChunkSize))
        {
            foreach (var position in await db.SourcePositions.AsNoTracking().Where(p => chunk.Contains(p.EntryId))
                .ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                result[position.EntryId] = new EntryPosition(position.Round, position.Index, position.RoundSeed, Utc(position.RoundStartedAt));
            }
        }
        return result;
    }

    /// <summary>
    /// The last kept program (shortened when it is a cut item-less fallback) and what the run removes. Without a point
    /// (<c>Extend</c>) every program stays.
    /// </summary>
    private static async Task<(EngineProgram? Last, ProgramCut Cut)> KeptEndAsync(SnugshelfDbContext db, Guid channelId, DateTimeOffset? point,
        CancellationToken cancellationToken)
    {
        var programs = db.ChannelPrograms.AsNoTracking().Where(p => p.ChannelId == channelId);
        if (point is not { } at)
        {
            var last = await programs.OrderByDescending(p => p.StartsAt).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            return (last is null ? null : ToEngine(last), ProgramCut.None);
        }
        var running = await programs.Where(p => p.StartsAt <= at && p.EndsAt > at).OrderByDescending(p => p.StartsAt)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (running is { ItemId: null, Role: ProgramRole.Fallback })
        {
            if (at > running.StartsAt)
                return (ToEngine(running) with { EndsAt = at }, new ProgramCut(running.StartsAt, null, running.Id, at));
            var before = await programs.Where(p => p.StartsAt < at).OrderByDescending(p => p.StartsAt)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            return (before is null ? null : ToEngine(before), new ProgramCut(at, running.Id, null, null));
        }
        if (running is not null)
            return (ToEngine(running), new ProgramCut(running.StartsAt, null, null, null));
        var lastBefore = await programs.Where(p => p.StartsAt <= at).OrderByDescending(p => p.StartsAt)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return (lastBefore is null ? null : ToEngine(lastBefore), new ProgramCut(at, null, null, null));
    }

    /// <summary>
    /// <see cref="ResumeState"/> per the contract in the remarks of <see cref="ScheduleEngine"/>: the kept programs of the last
    /// group, whole groups from the one running at the start of its occurrence, the content history of every random entry
    /// and the item of the last kept content program loaded regardless of eligibility.
    /// </summary>
    private async Task<ResumeState> ResumeAsync(SnugshelfDbContext db, Guid channelId, EngineChannel channel, IReadOnlyList<EngineBlock> blocks,
        IReadOnlyList<ScheduleEntry> entries, ChannelSources sources, EngineProgram? last, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var none = new Dictionary<Guid, IReadOnlyList<Guid>>();
        if (last is null)
            return new ResumeState(channel.Epoch > now ? channel.Epoch : now, 1, [], [], none, null);

        var programs = db.ChannelPrograms.AsNoTracking().Where(p => p.ChannelId == channelId && p.StartsAt <= last.StartsAt);
        var groupId = last.GroupId;
        var kept = Replace(await programs.Where(p => p.GroupId == groupId).OrderBy(p => p.StartsAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false), last);
        var occurrenceStart = engine.OccurrenceStart(channel, blocks, kept[0].StartsAt);
        var firstGroup = await programs.Where(p => p.EndsAt > occurrenceStart).OrderBy(p => p.StartsAt).Select(p => (long?)p.GroupId)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? groupId;
        var occurrence = Replace(await programs.Where(p => p.GroupId >= firstGroup).OrderBy(p => p.StartsAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false), last);

        var recent = new Dictionary<Guid, IReadOnlyList<Guid>>();
        var randomIds = entries.Where(e => e.Order == ScheduleOrder.Random).Select(e => (Guid?)e.Id).ToList();
        foreach (var chunk in randomIds.Chunk(ChunkSize))
        {
            var rows = await programs.Where(p => p.Role == ProgramRole.Content && p.ItemId != null && chunk.Contains(p.EntryId))
                .Select(p => new { EntryId = p.EntryId!.Value, p.GroupId, ItemId = p.ItemId!.Value, p.StartsAt })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var entry in rows.GroupBy(r => r.EntryId))
            {
                recent[entry.Key] = [.. entry.GroupBy(r => r.GroupId).OrderBy(g => g.Key).Select(g => g.MinBy(r => r.StartsAt)!.ItemId)];
            }
        }

        var lastContentProgram = await programs.Where(p => p.Role == ProgramRole.Content).OrderByDescending(p => p.StartsAt)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        SourceItem? lastContent = null;
        if (lastContentProgram is { ItemId: { } itemId, MediaVersionId: { } versionId })
        {
            lastContent = sources.ByEntry.Values.SelectMany(s => s).FirstOrDefault(s => s.ItemId == itemId && s.VersionId == versionId)
                ?? await ChannelRatingCalculator.ProgramItemAsync(db, kinds, itemId, versionId, cancellationToken).ConfigureAwait(false);
        }
        return new ResumeState(now, groupId + 1, kept, occurrence, recent, lastContent);
    }

    /// <summary>The rows as engine programs, the last one replaced by <paramref name="last"/> (a cut fallback keeps its new end).</summary>
    private static List<EngineProgram> Replace(IEnumerable<ChannelProgram> rows, EngineProgram last) =>
        [.. rows.Select(r => r.StartsAt == last.StartsAt ? last : ToEngine(r))];

    private static async Task<long> CutAsync(SnugshelfDbContext db, Guid channelId, ProgramCut cut, CancellationToken cancellationToken)
    {
        long dropped = 0;
        if (cut.DeleteAfter is { } after)
        {
            dropped += await db.ChannelPrograms.Where(p => p.ChannelId == channelId && p.StartsAt > after)
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
        if (cut.RemoveId is { } removeId)
            dropped += await db.ChannelPrograms.Where(p => p.Id == removeId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        if (cut is { ShortenId: { } shortenId, ShortenTo: { } shortenTo })
        {
            await db.ChannelPrograms.Where(p => p.Id == shortenId)
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.EndsAt, shortenTo), cancellationToken).ConfigureAwait(false);
        }
        return dropped;
    }

    /// <summary>Replaces the stored positions of the channel's entries by <paramref name="positions"/>, writing only changed rows.</summary>
    private static async Task WritePositionsAsync(SnugshelfDbContext db, ChannelScheduleLoad load, IReadOnlyDictionary<Guid, EntryPosition> positions,
        CancellationToken cancellationToken)
    {
        var stored = new Dictionary<Guid, SourcePosition>();
        foreach (var chunk in load.EntryIds.Chunk(ChunkSize))
        {
            foreach (var row in await db.SourcePositions.Where(p => chunk.Contains(p.EntryId)).ToListAsync(cancellationToken).ConfigureAwait(false))
                stored[row.EntryId] = row;
        }
        foreach (var entryId in load.EntryIds)
        {
            var has = positions.TryGetValue(entryId, out var position);
            var row = stored.GetValueOrDefault(entryId);
            if (!has)
            {
                if (row is not null)
                    db.SourcePositions.Remove(row);
                continue;
            }
            if (row is null)
            {
                db.SourcePositions.Add(new SourcePosition
                {
                    EntryId = entryId, Round = position!.Round, Index = position.Index, RoundSeed = position.RoundSeed,
                    RoundStartedAt = position.RoundStartedAt, UpdatedAt = load.Now,
                });
            }
            else if (row.Round != position!.Round || row.Index != position.Index || row.RoundSeed != position.RoundSeed
                || row.RoundStartedAt != position.RoundStartedAt)
            {
                (row.Round, row.Index, row.RoundSeed, row.RoundStartedAt, row.UpdatedAt) =
                    (position.Round, position.Index, position.RoundSeed, position.RoundStartedAt, load.Now);
            }
        }
    }

    private async Task<bool> ExistsAsync(Guid channelId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.Channels.AsNoTracking().AnyAsync(c => c.Id == channelId, cancellationToken).ConfigureAwait(false);
    }

    private static bool RatingChanged(ChannelScheduleLoad load, ChannelAudience after) =>
        load.Before is not { } before
        || before.AgeRating != after.AgeRating
        || before.HasUnrated != after.HasUnrated
        || before.RatingStale != after.RatingStale
        || !load.LibrariesBefore.ToHashSet().SetEquals(load.Rating?.Libraries ?? []);

    private static DateTimeOffset Utc(DateTimeOffset value) => new(value.UtcTicks, TimeSpan.Zero);

    private static EngineProgram ToEngine(ChannelProgram row) => new(Utc(row.StartsAt), Utc(row.EndsAt), row.ItemId, row.MediaVersionId,
        row.InPointTicks / TimeSpan.TicksPerMillisecond, row.OutPointTicks / TimeSpan.TicksPerMillisecond, row.Role, row.EntryId, row.GroupId, row.Title);

    private static ChannelProgram ToRow(Guid channelId, EngineProgram program) => new()
    {
        ChannelId = channelId,
        StartsAt = program.StartsAt,
        EndsAt = program.EndsAt,
        ItemId = program.ItemId,
        MediaVersionId = program.VersionId,
        InPointTicks = program.InMs * TimeSpan.TicksPerMillisecond,
        OutPointTicks = program.OutMs * TimeSpan.TicksPerMillisecond,
        Role = program.Role,
        EntryId = program.EntryId,
        GroupId = program.GroupId,
        Title = program.Title,
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "Channel {ChannelId} vanished during its schedule run")]
    private static partial void LogVanished(ILogger logger, Guid channelId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Channel {ChannelId} was not scheduled: its owner {OwnerId} is missing or disabled")]
    private static partial void LogOwnerMissing(ILogger logger, Guid channelId, Guid ownerId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Channel {ChannelId} skipped {Skipped} ineligible items and clips")]
    private static partial void LogSkipped(ILogger logger, Guid channelId, long skipped);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Channel {ChannelId} hit the program cap after {Programs} programs; the ticker continues the window")]
    private static partial void LogCapped(ILogger logger, Guid channelId, long programs);
}
