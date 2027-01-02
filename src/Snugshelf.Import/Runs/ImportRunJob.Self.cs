using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.Import.SelfImport;
using Snugshelf.Import.Watchlists;

namespace Snugshelf.Import.Runs;

/// <summary>Watchlist step and the self-import (D155 (h), (p)) of <c>import-run</c>.</summary>
public sealed partial class ImportRunJob
{
    /// <summary>Counter keys of a self-import in <c>Job.Result</c> (texts under <c>selfImport.result.*</c>).</summary>
    public static class SelfResultKeys
    {
        public const string WatchlistOnShelf = "self.watchlist-on-shelf";
        public const string WatchlistWishes = "self.watchlist-wishes";
        public const string WatchlistUnchanged = "self.watchlist-unchanged";
        public const string WatchlistSkipped = "self.watchlist-skipped";
        public const string WatchlistPrivate = "self.watchlist-private";
        public const string Playlists = "self.playlists";
        public const string PlaylistEntries = "self.playlist-entries";
        public const string PlaylistUnmatched = "self.playlist-unmatched";
        public const string Imported = "self.imported";
        public const string Unchanged = "self.unchanged";
        public const string Unmatched = "self.unmatched";
    }

    /// <summary>
    /// A self-import inside the run: one account of the source written into one user, filtered to the chosen parts, no
    /// <c>ImportRun</c>, no <c>AddedAt</c>, no <c>MissingSince</c>, no baseline. <see cref="AfterWrite"/> runs under the
    /// source lock with the matched source items (playlists).
    /// </summary>
    private sealed class SelfScope(Guid userId, string accountKey, string machineIdentifier, IReadOnlySet<SelfImportPart> parts)
    {
        public Guid UserId => userId;

        public string AccountKey => accountKey;

        public string MachineIdentifier => machineIdentifier;

        public Func<SourceConnection, IReadOnlyDictionary<string, Guid>, CancellationToken, Task>? AfterWrite { get; init; }

        public WriteOutcome? Written { get; set; }

        public bool Unmapped { get; set; }

        /// <summary>Only the chosen parts of a state: watched state with plays and position, or the rating, or both.</summary>
        public ImportedState? Filter(ImportedState state)
        {
            var watched = parts.Contains(SelfImportPart.Watched);
            var ratings = parts.Contains(SelfImportPart.Ratings);
            if (!watched && !ratings)
                return null;
            if (watched && ratings)
                return state;
            if (watched)
                return state with { Rating = null };
            return state.Rating is null ? null : new ImportedState(state.SourceItemKey, false, null, 0, null, 0, state.Rating, []);
        }
    }

    /// <summary>The configured server of a self-import and the signed-in account's key on it.</summary>
    private sealed record SelfTarget(Guid SourceId, string Machine, SelfImportServer Server, string AccountKey);

    /// <summary>
    /// The account map of a self-import: the signed-in account into the current user. A stored row of another user or a
    /// skip refuses the job (<see cref="RefuseStoredMap"/>). An account without a stored row is mapped by
    /// <see cref="StoreSelfMapAsync"/> once the server lists it.
    /// </summary>
    private static async Task<List<ImportAccountMap>> SelfMapAsync(SnugshelfDbContext db, Guid sourceId, SelfScope self, CancellationToken cancellationToken)
    {
        var stored = await StoredMapAsync(db, sourceId, self.AccountKey, cancellationToken).ConfigureAwait(false);
        RefuseStoredMap(stored, self.UserId);
        self.Unmapped = stored is null;
        return [new ImportAccountMap { ImportSourceId = sourceId, SourceAccountKey = self.AccountKey, UserId = self.UserId }];
    }

    private static Task<ImportAccountMap?> StoredMapAsync(SnugshelfDbContext db, Guid sourceId, string accountKey, CancellationToken cancellationToken) =>
        db.ImportAccountMaps.AsNoTracking()
            .FirstOrDefaultAsync(m => m.ImportSourceId == sourceId && m.SourceAccountKey == accountKey, cancellationToken);

    /// <summary>
    /// Records of one account belong to one user: a row of another user → <see cref="SelfImportErrors.AccountMappedElsewhere"/>,
    /// a skip (D155 (h)) → <see cref="SelfImportErrors.AccountSkipped"/>. No row or the same user passes.
    /// </summary>
    private static void RefuseStoredMap(ImportAccountMap? stored, Guid userId)
    {
        if (stored is null)
            return;
        if (stored.UserId is null)
            throw new JobFailedException(SelfImportErrors.AccountSkipped, "An admin excluded the source account from the import of this source.");
        if (stored.UserId != userId)
            throw new JobFailedException(SelfImportErrors.AccountMappedElsewhere, "The source account is mapped to another user of this source.");
    }

    /// <summary>
    /// Maps an unmapped signed-in account to the current user, so admin runs import it for that user. A stored row is
    /// never changed. An admin save in between wins (unique key) and is checked like a stored row.
    /// </summary>
    private static async Task StoreSelfMapAsync(SnugshelfDbContext db, Guid sourceId, SelfScope self, CancellationToken cancellationToken)
    {
        if (!self.Unmapped)
            return;
        var map = new ImportAccountMap { ImportSourceId = sourceId, SourceAccountKey = self.AccountKey, UserId = self.UserId };
        db.ImportAccountMaps.Add(map);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            db.Entry(map).State = EntityState.Detached;
            var stored = await StoredMapAsync(db, sourceId, self.AccountKey, cancellationToken).ConfigureAwait(false);
            if (stored is null)
                throw;
            RefuseStoredMap(stored, self.UserId);
        }
        self.Unmapped = false;
    }

    /// <summary>
    /// Watchlist step of an admin run: every read account with a user. Private watchlists are counted, a source error
    /// (429 after the backoff included) ends the step and is reported; the run itself goes on.
    /// </summary>
    private async Task<ImportRunWatchlistReport> ImportWatchlistsAsync(
        IWatchlistSource source, SourceConnection connection, IReadOnlyList<SourceAccount> accounts, IReadOnlyList<ImportAccountMap> maps, bool dryRun,
        CancellationToken cancellationToken)
    {
        var total = new WatchlistOutcome();
        var hidden = new List<string>();
        var skipped = new List<ImportRunWatchlistSkipped>();
        string? error = null;
        foreach (var map in maps.OrderBy(m => m.SourceAccountKey, StringComparer.Ordinal))
        {
            if (accounts.FirstOrDefault(a => a.Key == map.SourceAccountKey) is not { } account || map.UserId is not { } userId)
                continue;
            try
            {
                var read = await source.ReadAsync(connection, account, cancellationToken).ConfigureAwait(false);
                if (read.Private)
                {
                    hidden.Add(account.Key);
                    continue;
                }
                var outcome = await watchlists.ApplyAsync(userId, read.Entries, dryRun, cancellationToken).ConfigureAwait(false);
                skipped.AddRange(outcome.Skipped.Select(s => new ImportRunWatchlistSkipped(account.Key, s.Title, s.Year, s.Kind)));
                outcome.MergeInto(total);
            }
            catch (SourceUnavailableException e)
            {
                error = e.Code;
                LogWatchlistStopped(logger, account.Key, e.Code);
                break;
            }
        }
        return new ImportRunWatchlistReport(total.OnShelf, total.Wishes, total.Unchanged, hidden, [.. skipped.Take(ImportRunWatchlistReport.MaxSkipped)],
            skipped.Count, error);
    }

    /// <summary>
    /// Self-import job (D155 (h), (p)): takes the token from <see cref="SelfImportSessions"/> (none →
    /// <see cref="SelfImportErrors.SignInExpired"/>), imports the watchlist without a lock, then playlists, watched state and ratings
    /// of the chosen configured server under its import lock. The token is dropped at the end or on failure.
    /// </summary>
    private async Task RunSelfAsync(IJobContext context, SelfImportJobParameters self, CancellationToken cancellationToken)
    {
        var token = sessions.Peek(self.UserId, self.SourceType, self.TokenId)
            ?? throw new JobFailedException(SelfImportErrors.SignInExpired, "The sign-in of this import is gone; sign in again.");
        try
        {
            var source = await SelfSourceAsync(self.SourceType, cancellationToken).ConfigureAwait(false);
            var parts = self.Parts.ToHashSet();
            var result = new Dictionary<string, long>();
            SelfTarget? target = null;
            if (parts.Overlaps([SelfImportPart.Playlists, SelfImportPart.Watched, SelfImportPart.Ratings]))
            {
                if (context.TargetType != JobTargetTypes.ImportSource || context.TargetId is not { } sourceId || self.MachineIdentifier is not { } machine)
                    throw new JobFailedException(SelfImportErrors.ServerNotConfigured, "Playlists, watched state and ratings need a configured server.");
                var identity = await source.GetIdentityAsync(token, cancellationToken).ConfigureAwait(false);
                var server = (await source.GetServersAsync(token, cancellationToken).ConfigureAwait(false)).FirstOrDefault(s => s.MachineIdentifier == machine)
                    ?? throw new JobFailedException(SelfImportErrors.ServerNotConfigured, "The signed-in account has no access to the chosen server.");
                var accountKey = source.AccountKeyOn(identity, server);
                // Before the watchlist, so a refused account writes nothing; SelfMapAsync checks again under the lock.
                await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
                    RefuseStoredMap(await StoredMapAsync(db, sourceId, accountKey, cancellationToken).ConfigureAwait(false), self.UserId);
                target = new SelfTarget(sourceId, machine, server, accountKey);
            }

            if (parts.Contains(SelfImportPart.Watchlist))
            {
                var read = await source.ReadOwnWatchlistAsync(token, cancellationToken).ConfigureAwait(false);
                var outcome = await watchlists.ApplyAsync(self.UserId, read.Entries, false, cancellationToken).ConfigureAwait(false);
                result[SelfResultKeys.WatchlistOnShelf] = outcome.OnShelf;
                result[SelfResultKeys.WatchlistWishes] = outcome.Wishes;
                result[SelfResultKeys.WatchlistUnchanged] = outcome.Unchanged;
                result[SelfResultKeys.WatchlistSkipped] = outcome.Skipped.Count;
                result[SelfResultKeys.WatchlistPrivate] = read.Private ? 1 : 0;
                context.ReportProgress(0.1);
            }

            if (target is { } t)
            {
                PlaylistImportOutcome? playlistOutcome = null;
                var scope = new SelfScope(self.UserId, t.AccountKey, t.Machine, parts)
                {
                    AfterWrite = parts.Contains(SelfImportPart.Playlists)
                        ? async (connection, targets, ct) =>
                        {
                            var userConnection = new SourceConnection(connection.Url, t.Server.AccessToken ?? token);
                            var read = await source.GetPlaylistsAsync(userConnection, ct).ConfigureAwait(false);
                            playlistOutcome = await playlists.ImportAsync(self.UserId,
                                [.. read.Select(p => (source.PlaylistImportKey(t.Machine, p), p))], targets, ct).ConfigureAwait(false);
                        }
                        : null,
                };
                var progress = new Progress(context, bus, t.SourceId, Guid.Empty, publish: false);
                await ExecuteAsync(t.SourceId, Guid.Empty, new ImportRunJobParameters(DryRun: false, Watchlist: false), progress, cancellationToken, scope).ConfigureAwait(false);
                var counters = scope.Written?.Users.GetValueOrDefault(self.UserId) ?? new UserCounters();
                if (parts.Overlaps([SelfImportPart.Watched, SelfImportPart.Ratings]))
                {
                    result[SelfResultKeys.Imported] = counters.Imported;
                    result[SelfResultKeys.Unchanged] = counters.Unchanged;
                    result[SelfResultKeys.Unmatched] = counters.Unmatched + counters.Conflicts;
                }
                if (playlistOutcome is { } p)
                {
                    result[SelfResultKeys.Playlists] = p.Playlists;
                    result[SelfResultKeys.PlaylistEntries] = p.Entries;
                    result[SelfResultKeys.PlaylistUnmatched] = p.Unmatched;
                }
            }
            context.SetResult(result);
            LogSelfImportFinished(logger, context.JobId, self.UserId);
        }
        catch (SourceUnavailableException e)
        {
            throw new JobFailedException(e.Code, e.Message);
        }
        finally
        {
            sessions.Remove(self.TokenId);
        }
    }

    /// <summary>
    /// The self-import capability of an available type; a registered self-import type that is not available now fails with
    /// <see cref="ImportErrors.SourceTypeUnavailable"/>, any other type with <see cref="ImportErrors.SourceTypeUnknown"/>.
    /// </summary>
    private async Task<ISelfImportSource> SelfSourceAsync(string type, CancellationToken cancellationToken)
    {
        var available = await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false);
        if (sources.TryGet(type, available, out var handle) && handle.SelfImport is { } source)
            return source;
        if (registry.Find(type) is { } info && info.Has(ImportSourceCapabilities.SelfImport))
            throw new JobFailedException(ImportErrors.SourceTypeUnavailable, $"The self-import type '{type}' is not available now.");
        throw new JobFailedException(ImportErrors.SourceTypeUnknown, $"No self-import for type '{type}'.");
    }

    [Microsoft.Extensions.Logging.LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "Watchlist step stopped at account {AccountKey} ({Code})")]
    private static partial void LogWatchlistStopped(Microsoft.Extensions.Logging.ILogger logger, string accountKey, string code);

    [Microsoft.Extensions.Logging.LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Information, Message = "Self-import job {JobId} of user {UserId} finished")]
    private static partial void LogSelfImportFinished(Microsoft.Extensions.Logging.ILogger logger, Guid jobId, Guid userId);
}
