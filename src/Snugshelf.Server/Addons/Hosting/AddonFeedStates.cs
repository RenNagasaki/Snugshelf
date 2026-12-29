using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.Addons;
using Snugshelf.Data.Housekeeping;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary><see cref="IAddonFeedStates"/> of one addon (contract 1.8.0) over the rows whose <c>SourceKind</c> is its id.</summary>
public sealed class AddonFeedStates(AddonContext context, AddonDbAccess access) : IAddonFeedStates
{
    /// <summary>The states of the same addon on <paramref name="db"/> and its transaction, until <paramref name="gate"/> closes.</summary>
    public AddonFeedStates Bind(SnugshelfDbContext db, AddonBoundGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        return new AddonFeedStates(context, AddonDbAccess.Bound(db, gate));
    }

    public async Task<IReadOnlyList<AddonFeedState>> GetAsync(Guid userId, IReadOnlyCollection<string> externalIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(externalIds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(externalIds.Count, IAddonFeedStates.MaxPageSize, nameof(externalIds));
        foreach (var externalId in externalIds)
            Check(externalId, nameof(externalIds));
        if (externalIds.Count == 0)
            return [];
        var wanted = externalIds.Distinct(StringComparer.Ordinal).ToList();
        return await access.ReadAsync(db => Views(Rows(db, userId).Where(s => wanted.Contains(s.ExternalId))).ToListAsync(cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<AddonFeedStatePage> ListAsync(Guid userId, string? afterExternalId = null, int limit = 100, CancellationToken cancellationToken = default)
    {
        CheckLimit(limit);
        if (afterExternalId is not null)
            Check(afterExternalId, nameof(afterExternalId));
        var states = await access.ReadAsync(db =>
        {
            var rows = Rows(db, userId);
            if (afterExternalId is not null)
                rows = rows.Where(s => s.ExternalId.CompareTo(afterExternalId) > 0);
            return Views(rows.OrderBy(s => s.ExternalId).Take(limit + 1)).ToListAsync(cancellationToken);
        }, cancellationToken).ConfigureAwait(false);
        return states.Count > limit ? new AddonFeedStatePage(states[..limit], states[limit - 1].ExternalId) : new AddonFeedStatePage(states, null);
    }

    public async Task<AddonFeedState?> SetAsync(Guid userId, string externalId, bool? watched, int? positionSeconds, CancellationToken cancellationToken = default)
    {
        Check(externalId, nameof(externalId));
        if (watched is null && positionSeconds is null)
            throw new ArgumentException("Pass watched, a position or both.", nameof(watched));
        if (positionSeconds is { } position)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(position, nameof(positionSeconds));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(position, IAddonFeedStates.MaxPositionSeconds, nameof(positionSeconds));
        }
        return await InTransactionAsync(db => WriteAsync(db, userId, externalId, watched, positionSeconds, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> DeleteForUserAsync(Guid userId, CancellationToken cancellationToken = default) =>
        await DeleteAsync(db => Rows(db, userId).ExecuteDeleteAsync(cancellationToken), cancellationToken).ConfigureAwait(false);

    public async Task<int> DeleteOlderThanAsync(DateTimeOffset before, int limit = IAddonFeedStates.MaxPageSize, CancellationToken cancellationToken = default)
    {
        CheckLimit(limit);
        var addonId = context.Id;
        var batch = await DeleteAsync(
            db => HousekeepingDelete.BatchAsync(db.FeedEntryStates, s => s.SourceKind == addonId && s.UpdatedAt < before, limit, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        return batch.Deleted;
    }

    private Task<T> DeleteAsync<T>(Func<SnugshelfDbContext, Task<T>> delete, CancellationToken cancellationToken) =>
        InTransactionAsync(async db =>
        {
            await AddonRowLock.TakeAsync(db, context.Id, cancellationToken).ConfigureAwait(false);
            return await delete(db).ConfigureAwait(false);
        }, cancellationToken);

    private Task<T> InTransactionAsync<T>(Func<SnugshelfDbContext, Task<T>> write, CancellationToken cancellationToken) =>
        access.WriteAsync(async db =>
        {
            var own = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false) : null;
            await using (own)
            {
                var result = await write(db).ConfigureAwait(false);
                if (own is not null)
                    await own.CommitAsync(cancellationToken).ConfigureAwait(false);
                return result;
            }
        }, cancellationToken);

    private async Task<AddonFeedState?> WriteAsync(SnugshelfDbContext db, Guid userId, string externalId, bool? watched, int? positionSeconds,
        CancellationToken cancellationToken)
    {
        DateTimeOffset? now = SnugshelfDbContext.TruncateToMicroseconds(context.TimeProvider.GetUtcNow());
        var row = Rows(db, userId).Where(s => s.ExternalId == externalId);
        for (var attempt = 0; ; attempt++)
        {
            var updated = await row.ExecuteUpdateAsync(u =>
            {
                u.SetProperty(s => s.UpdatedAt, now.Value);
                if (watched == true)
                    u.SetProperty(s => s.WatchedAt, s => s.WatchedAt ?? now);
                else if (watched == false)
                    u.SetProperty(s => s.WatchedAt, (DateTimeOffset?)null);
                if (positionSeconds is not null)
                    u.SetProperty(s => s.PositionSeconds, positionSeconds);
            }, cancellationToken).ConfigureAwait(false);
            if (updated > 0)
                return await Views(row).SingleAsync(cancellationToken).ConfigureAwait(false);
            if (!await db.Users.AnyAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false))
                return null;

            var state = new FeedEntryState
            {
                UserId = userId, SourceKind = context.Id, ExternalId = externalId, WatchedAt = watched == true ? now : null, PositionSeconds = positionSeconds,
                UpdatedAt = now.Value,
            };
            db.FeedEntryStates.Add(state);
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return new AddonFeedState(externalId, state.WatchedAt, state.PositionSeconds, state.UpdatedAt);
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                // A parallel call created the row or the user went; EF rolled back to its savepoint, so the transaction goes on.
            }
            finally
            {
                db.Entry(state).State = EntityState.Detached;
            }
        }
    }

    private IQueryable<FeedEntryState> Rows(SnugshelfDbContext db, Guid userId)
    {
        var addonId = context.Id;
        return db.FeedEntryStates.Where(s => s.UserId == userId && s.SourceKind == addonId);
    }

    private static IQueryable<AddonFeedState> Views(IQueryable<FeedEntryState> rows) =>
        rows.Select(s => new AddonFeedState(s.ExternalId, s.WatchedAt, s.PositionSeconds, s.UpdatedAt));

    private static void Check(string externalId, string parameter)
    {
        if (!FeedRules.IsValidExternalId(externalId))
            throw new ArgumentException($"External id '{externalId}' does not match {FeedRules.ExternalIdPattern}.", parameter);
    }

    private static void CheckLimit(int limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, IAddonFeedStates.MaxPageSize);
    }
}
