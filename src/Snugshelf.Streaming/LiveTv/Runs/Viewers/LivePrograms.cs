using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Data;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>A materialized program as the viewer side needs it; ticks of the item for the in- and out-point.</summary>
public sealed record LiveProgram(
    long Id,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    ProgramRole Role,
    Guid? ItemId,
    Guid? MediaVersionId,
    long InPointTicks,
    long OutPointTicks)
{
    /// <summary>Item position at channel time <paramref name="at"/>: <c>InPoint + (at - StartsAt)</c>, clamped to the program.</summary>
    public long PositionAt(DateTimeOffset at) =>
        Math.Clamp(InPointTicks + (at - StartsAt).Ticks, InPointTicks, Math.Max(InPointTicks, OutPointTicks));
}

/// <summary>Program reads of the viewer side, one indexed query each (<c>ChannelId</c>, <c>StartsAt</c>).</summary>
public static class LivePrograms
{
    /// <summary>The program covering <paramref name="at"/> (start inclusive, end exclusive), or <c>null</c>.</summary>
    public static Task<LiveProgram?> AtAsync(SnugshelfDbContext db, Guid channelId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return Select(db.ChannelPrograms.AsNoTracking()
                .Where(p => p.ChannelId == channelId && p.StartsAt <= at && p.EndsAt > at)
                .OrderByDescending(p => p.StartsAt))
            .FirstOrDefaultAsync(cancellationToken);
    }

    public static Task<LiveProgram?> ByIdAsync(SnugshelfDbContext db, long programId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return Select(db.ChannelPrograms.AsNoTracking().Where(p => p.Id == programId)).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>The first program with an item starting at or after <paramref name="from"/> and not after <paramref name="until"/>.</summary>
    public static Task<LiveProgram?> NextWithItemAsync(SnugshelfDbContext db, Guid channelId, DateTimeOffset from, DateTimeOffset until,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return Select(db.ChannelPrograms.AsNoTracking()
                .Where(p => p.ChannelId == channelId && p.StartsAt >= from && p.StartsAt <= until && p.ItemId != null)
                .OrderBy(p => p.StartsAt))
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>The program's version, else <see cref="MediaParts.DefaultVersion"/> of its item; <c>null</c> without an item or a present file.</summary>
    public static async Task<Guid?> VersionOfAsync(SnugshelfDbContext db, LiveProgram program, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(program);
        if (program.ItemId is not { } itemId)
            return null;
        if (program.MediaVersionId is { } versionId)
            return versionId;
        var versions = await db.MediaVersions.AsNoTracking().Include(v => v.Files)
            .Where(v => v.ItemId == itemId && v.RemovedAt == null).ToListAsync(cancellationToken).ConfigureAwait(false);
        return MediaParts.DefaultVersion(versions)?.Id;
    }

    private static IQueryable<LiveProgram> Select(IQueryable<ChannelProgram> programs) =>
        programs.Select(p => new LiveProgram(p.Id, p.StartsAt, p.EndsAt, p.Role, p.ItemId, p.MediaVersionId, p.InPointTicks, p.OutPointTicks));
}
