using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Metadata.Providers;

namespace Snugshelf.Metadata.Refresh;

/// <summary>
/// Job <c>metadata-refresh</c> (Ziel = Bibliothek oder Item, D48, D62). Hält <c>scan:{lib}</c>, damit Scan und Refresh
/// nie dieselben Items zugleich schreiben. Je Item der obersten Ebene eine Transaktion, Netzabrufe vorher in einem Vorlauf
/// ohne Transaktion (<see cref="RemoteCalls"/>, R-H1/B1-b). Danach
/// <c>ItemIdentityChanged</c> für alle Items mit geänderten externen IDs. It, <c>ItemsChanged</c> and <c>ItemsMerged</c> are
/// published also when the job ends by cancellation or an error, for the items committed until then. War TMDB nicht erreichbar, bleiben die lokalen
/// Daten, eine <c>AdminNotice</c> meldet es (bei einem Wechsel der Episodenordnung <c>metadata.ordering_failed</c>:
/// die alte Zuordnung bleibt, kein Event). Nach dem Commit jedes Items verwirft er dessen geänderte
/// <c>EffectiveAgeRating</c> im Sichtbarkeits-Cache. Ein Lauf über die ganze Bibliothek (auch nach einem Wechsel von
/// <c>RatingCountry</c>, D66 Punkt 4) meldet Rohwerte ohne Treffer als <c>metadata.rating_unmapped</c> mit der Zahl der Items.
/// Zusammenführen (D67): nach dem Commit Cache für Ziel samt Nachkommen und gelöschte Items verwerfen, Hinweise anlegen,
/// <c>ItemIdentityChanged</c> mit dem Ziel. Brauchen Teilnehmer weitere Locks, rollt das Item zurück, der Job holt sie
/// (vor <c>BeginTransaction</c>) und wiederholt es. Zähler <c>reactivated</c>/<c>reactivate-ambiguous</c> in <c>Job.Result</c>,
/// ebenso <c>versions-merged</c>/<c>versions-ambiguous</c> für das Zusammenführen von Versionen (D75). Ein Lauf über die ganze
/// Bibliothek prüft alle obersten Items und führt so auch Doppel zusammen, die vor M2 entstanden sind.
/// </summary>
public sealed partial class MetadataRefreshJobHandler(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IJobLock locks,
    MetadataRefresher refresher,
    IImageFiles images,
    IEventBus events,
    IAdminNotices notices,
    IItemVisibilityCache visibility,
    ISessionRegistry sessions,
    ILibraryTypeRegistry libraryTypes,
    IMetadataProviderRegistry providerRegistry,
    ILogger<MetadataRefreshJobHandler> logger) : IJobHandler
{
    public const string LibraryNotFoundCode = "library.not_found";
    public const string LibraryDeletingCode = "library.deleting";
    public const string FailedCode = "metadata.refresh_failed";
    public const string ProviderUnavailableNotice = "metadata.provider_unavailable";
    public const string OrderingFailedNotice = "metadata.ordering_failed";
    public const string RatingUnmappedNotice = "metadata.rating_unmapped";
    public const string ReactivatedResult = "reactivated";
    public const string AmbiguousResult = "reactivate-ambiguous";
    public const string VersionsMergedResult = "versions-merged";
    public const string VersionsAmbiguousResult = "versions-ambiguous";

    /// <summary>Counter of top-level items no active provider of the library's list serves (D169 (5)); they stay unchanged.</summary>
    public const string NoProviderResult = "noProvider";

    public string Kind => JobKinds.MetadataRefresh;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var parameters = context.ReadParameters<MetadataRefreshJobParameters>();
        Guid libraryId;
        IReadOnlyList<Guid>? requested;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            if (context.TargetType == JobTargetTypes.Item)
            {
                var itemId = context.TargetId ?? throw new JobFailedException(ItemErrors.NotFound);
                libraryId = await db.Items.Where(i => i.Id == itemId).Select(i => (Guid?)i.LibraryId).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
                    ?? throw new JobFailedException(ItemErrors.NotFound, "Item not found.");
                requested = [itemId];
            }
            else
            {
                libraryId = context.TargetId ?? throw new JobFailedException(LibraryNotFoundCode);
                requested = parameters.ItemIds;
            }
        }

        await using var held = await locks.AcquireAllAsync([JobLockKeys.Scan(libraryId)], cancellationToken).ConfigureAwait(false);
        Library library;
        List<Guid> tops;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            library = await db.Libraries.AsNoTracking().SingleOrDefaultAsync(l => l.Id == libraryId, cancellationToken).ConfigureAwait(false)
                ?? throw new JobFailedException(LibraryNotFoundCode, "Library not found.");
            if (library.DeletingAt is not null)
                throw new JobFailedException(LibraryDeletingCode, "The library is being deleted.");
            if (!libraryTypes.IsRegistered(library.Type))
            {
                // ADDONS.md 9.2: the type's addon is disabled or missing, nothing is refreshed until it is back.
                context.SetResult(new Dictionary<string, long>(StringComparer.Ordinal) { [LibraryJobResults.TypeUnavailable] = 1 });
                return;
            }
            tops = requested is null
                ? await db.Items.AsNoTracking().Where(i => i.LibraryId == libraryId && i.ParentId == null && i.RemovedAt == null)
                    .OrderBy(i => i.SortTitle).ThenBy(i => i.Id).Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false)
                : await TopLevelAsync(db, libraryId, requested, includeRemoved: true, cancellationToken).ConfigureAwait(false);
        }

        var changed = new List<Guid>();
        var refreshed = new List<Guid>();
        var merged = new List<MergedItem>();
        var failedProviders = new List<string>();
        var noProvider = 0;
        var failures = 0;
        var unmapped = 0;
        var reactivated = 0;
        var ambiguous = 0;
        var versionsMerged = 0;
        var versionsAmbiguous = 0;
        var explicitItem = context.TargetType == JobTargetTypes.Item;
        try
        {
            for (var index = 0; index < tops.Count; index++)
            {
                if (await RefreshWithRetryAsync(library, tops[index], explicitItem, cancellationToken).ConfigureAwait(false) is not { } outcome)
                {
                    failures++;
                }
                else
                {
                    changed.AddRange(outcome.IdentityChanged);
                    merged.AddRange(outcome.MergedPairs);
                    if (!outcome.Merged.Contains(tops[index]))
                        refreshed.Add(tops[index]);
                    failedProviders.AddRange(outcome.FailedProviders.Where(p => !failedProviders.Contains(p)));
                    if (outcome.NoProvider)
                        noProvider++;
                    unmapped += outcome.UnmappedRatings;
                    reactivated += outcome.ReactivatedCount;
                    ambiguous += outcome.AmbiguousCount;
                    versionsMerged += outcome.VersionsMergedCount;
                    versionsAmbiguous += outcome.VersionsAmbiguousCount;
                    images.Delete(outcome.ObsoleteImages);
                    var invalidate = outcome.VisibilityChanged.Concat(outcome.Reactivated).Concat(outcome.Merged).Distinct().ToList();
                    if (invalidate.Count > 0)
                        visibility.InvalidateItems(invalidate);
                    foreach (var notice in outcome.Notices)
                        await notices.RaiseAsync(notice.Severity, notice.Code, notice.Scope, notice.Message, CancellationToken.None).ConfigureAwait(false);
                }
                context.ReportProgress((index + 1d) / tops.Count);
            }
        }
        finally
        {
            // Auch bei Failed (D67 Punkt 7), der letzte Aufruf gilt.
            context.SetResult(new Dictionary<string, long>(StringComparer.Ordinal)
            {
                [ReactivatedResult] = reactivated,
                [AmbiguousResult] = ambiguous,
                [VersionsMergedResult] = versionsMerged,
                [VersionsAmbiguousResult] = versionsAmbiguous,
                [NoProviderResult] = noProvider,
            });
            // Also when cancelled or failed: every item in the lists is already committed.
            if (changed.Count > 0)
                events.Publish(new ItemIdentityChanged(libraryId, changed));
            // Client-Events (M2 Welle 0b): geänderte oberste Items und zusammengeführte Paare, der Host übersetzt und drosselt.
            if (refreshed.Count > 0)
                events.Publish(new ItemsChanged(libraryId, refreshed));
            if (merged.Count > 0)
                events.Publish(new ItemsMerged(libraryId, merged));
        }

        // Other addons report their failures through addon.handler_failed; their outage is silent like an inactive provider.
        var firstPartyFailed = failedProviders.Where(p => providerRegistry.Find(p) is { FirstParty: true }).ToList();
        if (firstPartyFailed.Count > 0)
        {
            var names = string.Join(", ", firstPartyFailed);
            await notices.RaiseAsync(AdminNoticeSeverity.Warning, parameters.OrderingChanged ? OrderingFailedNotice : ProviderUnavailableNotice,
                libraryId.ToString(), parameters.OrderingChanged
                    ? $"The new episode ordering of library {library.Name} could not be applied, metadata provider {names} was not reachable. Refresh the library again."
                    : $"Metadata provider {names} was not reachable while refreshing library {library.Name}, stored metadata was kept.",
                CancellationToken.None).ConfigureAwait(false);
        }
        if (unmapped > 0 && requested is null)
        {
            await notices.RaiseAsync(AdminNoticeSeverity.Warning, RatingUnmappedNotice, libraryId.ToString(),
                $"{unmapped} items of library {library.Name} have a content rating without an age rating for {library.RatingCountry}. "
                + "Users with an age limit see them as unrated.",
                CancellationToken.None).ConfigureAwait(false);
        }
        if (tops.Count > 0 && failures == tops.Count)
            throw new JobFailedException(FailedCode, "No item could be refreshed.");
    }

    /// <summary>
    /// Ein Item der obersten Ebene, nach dem Commit. <c>null</c>, wenn es scheiterte. Erst ein Vorlauf ohne Transaktion mit
    /// allen Netzabrufen (<see cref="RemoteCalls"/>, R-H1/B1-b), dann die Transaktion nur um Abgleich und <c>SaveChanges</c>.
    /// Ein Schreibkonflikt wird einmal wiederholt. Verlangt das Zusammenführen Locks der Teilnehmer, ist das Item schon
    /// zurückgerollt: Locks holen (Rang über <c>scan:{lib}</c>, vor <c>BeginTransaction</c>, D67 Punkt 6) und das Item
    /// wiederholen. Fehlt in der Transaktion ein Abruf (Ziel nach dem Zusammenführen, <c>PATCH</c> zwischen den
    /// Durchläufen), ist das Item ebenfalls zurückgerollt: einmal für das genannte Item nachholen, danach Abrufe in der
    /// Transaktion zulassen.
    /// </summary>
    private async Task<RefreshOutcome?> RefreshWithRetryAsync(Library library, Guid itemId, bool explicitItem, CancellationToken cancellationToken)
    {
        var held = new HashSet<string>(StringComparer.Ordinal) { JobLockKeys.Scan(library.Id) };
        var extra = new List<IAsyncDisposable>();
        var remote = new RemoteCalls();
        Guid? prefetch = itemId;
        var prefetches = 0;
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var request = new RefreshRequest(explicitItem, held);
                    if (prefetch is { } top)
                    {
                        prefetch = null;
                        prefetches++;
                        await PrefetchAsync(library, top, request, remote, cancellationToken).ConfigureAwait(false);
                    }
                    var outcome = await RefreshOneAsync(library, itemId, request, remote, cancellationToken).ConfigureAwait(false);
                    if (outcome.LocksRequired.Count == 0)
                        return outcome;
                    if (outcome.LocksRequired.All(held.Contains))
                        throw new InvalidOperationException("Merge participants asked for locks that are already held.");
                    extra.Add(await locks.AcquireAllAsync(outcome.LocksRequired, cancellationToken).ConfigureAwait(false));
                    held.UnionWith(outcome.LocksRequired);
                    attempt--;
                }
                catch (RemoteCallMissedException e)
                {
                    LogPrefetchMissed(logger, itemId, e.TopItemId, prefetches < MaxPrefetches);
                    if (prefetches < MaxPrefetches)
                        prefetch = e.TopItemId;
                    else
                        remote.AllowLive = true;
                    attempt--;
                }
                catch (DbUpdateException e) when (attempt < 2)
                {
                    // Gleichzeitig angelegte Stammzeilen (Genre, Person …) oder ein PATCH dazwischen: einmal frisch versuchen.
                    LogRetry(logger, e, itemId);
                }
                catch (Exception e) when (e is DbUpdateException or IOException or InvalidOperationException)
                {
                    LogItemFailed(logger, e, itemId);
                    return null;
                }
            }
        }
        finally
        {
            for (var i = extra.Count - 1; i >= 0; i--)
                await extra[i].DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Vorläufe je Item (das Item selbst, dann einmal nachholen), danach Abrufe in der Transaktion.</summary>
    internal const int MaxPrefetches = 2;

    /// <summary>Vorlauf ohne Transaktion in einem eigenen, danach verworfenen Kontext: nur lesen und Netzabrufe sammeln.</summary>
    private async Task PrefetchAsync(Library library, Guid itemId, RefreshRequest request, RemoteCalls remote, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var item = await db.Items.SingleOrDefaultAsync(i => i.Id == itemId, cancellationToken).ConfigureAwait(false);
        if (item is not null)
            await refresher.PrefetchAsync(db, library, item, request, remote, cancellationToken).ConfigureAwait(false);
    }

    private async Task<RefreshOutcome> RefreshOneAsync(Library library, Guid itemId, RefreshRequest request, RemoteCalls remote, CancellationToken cancellationToken)
    {
        var afterTransaction = new List<Action>();
        try
        {
            return await RefreshInTransactionAsync(library, itemId, request with { AfterTransaction = afterTransaction }, remote, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            foreach (var action in afterTransaction)
                action();
        }
    }

    private async Task<RefreshOutcome> RefreshInTransactionAsync(Library library, Guid itemId, RefreshRequest request, RemoteCalls remote, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var item = await db.Items.SingleOrDefaultAsync(i => i.Id == itemId, cancellationToken).ConfigureAwait(false);
        if (item is null)
            return RefreshOutcome.Empty;
        var outcome = await refresher.RefreshAsync(db, library, item, request, remote, cancellationToken).ConfigureAwait(false);
        if (outcome.LocksRequired.Count > 0)
            return outcome;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        // Beim Zusammenführen umgehängte Sessions (D81, B-4, H-5) hängt das Register ebenfalls um.
        sessions.ApplyEnded(db.SessionEndings.Drain());
        return outcome;
    }

    /// <summary>
    /// Die Items der obersten Ebene zu den genannten (Episode → Serie). Genannte entfernte Items nur mit <paramref name="includeRemoved"/>
    /// (der Job nimmt sie immer mit: Ein Scan meldet ein Item, das in diesem Lauf ganz fehlt, für den Rückweg nach D67).
    /// Abfrage in Blöcken zu <see cref="IdChunk"/> (B1-a): Zusammengeführte Aufträge nach einem Vollscan tragen alle IDs des
    /// Scans, EF Core macht unter SQLite aus <c>Contains</c> einen Parameter je ID (Grenze 32.766).
    /// </summary>
    internal static async Task<List<Guid>> TopLevelAsync(SnugshelfDbContext db, Guid libraryId, IReadOnlyList<Guid> ids, bool includeRemoved, CancellationToken cancellationToken)
    {
        var result = new HashSet<Guid>();
        var pending = new HashSet<Guid>(ids);
        for (var depth = 0; depth < 8 && pending.Count > 0; depth++)
        {
            var parents = new HashSet<Guid>();
            foreach (var chunk in pending.Chunk(IdChunk))
            {
                var rows = await db.Items.AsNoTracking().Where(i => chunk.Contains(i.Id) && i.LibraryId == libraryId)
                    .Select(i => new { i.Id, i.ParentId, i.RemovedAt }).ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (var row in rows)
                {
                    if (row.ParentId is { } parent)
                        parents.Add(parent);
                    else if (includeRemoved || row.RemovedAt is null)
                        result.Add(row.Id);
                }
            }
            pending = parents;
        }
        return [.. result];
    }

    /// <summary>IDs je Abfrage in <see cref="TopLevelAsync"/>, wie <c>ItemVisibilityCache</c>.</summary>
    internal const int IdChunk = 500;

    [LoggerMessage(Level = LogLevel.Information, Message = "Refresh of item {ItemId} hit a write conflict, retrying")]
    private static partial void LogRetry(ILogger logger, Exception exception, Guid itemId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Refresh of item {ItemId} needs a remote call that was not prefetched for {TopItemId}, prefetching again: {Again}")]
    private static partial void LogPrefetchMissed(ILogger logger, Guid itemId, Guid topItemId, bool again);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refresh of item {ItemId} failed")]
    private static partial void LogItemFailed(ILogger logger, Exception exception, Guid itemId);
}

/// <summary>
/// Abonnent von <c>ItemsScanned</c> (ARCHITECTURE §5 Schritt 4): stellt nur einen <c>metadata-refresh</c> der Bibliothek
/// mit den Items der obersten Ebene ein (Review E-4: kein Schreiben im Handler des Events). Wartende Aufträge werden
/// zusammengeführt, über <see cref="JobParameterLimits.MaxIds"/> hinaus zur ganzen Bibliothek.
/// </summary>
public sealed partial class ItemsScannedSubscriber(IEventBus bus, IServiceProvider services, ILogger<ItemsScannedSubscriber> logger) : IHostedService, IDisposable
{
    private IDisposable? _subscription;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _subscription = bus.Subscribe<ItemsScanned>(e => _ = EnqueueAsync(e));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _subscription?.Dispose();
        _subscription = null;
        return Task.CompletedTask;
    }

    internal async Task EnqueueAsync(ItemsScanned scanned)
    {
        if (scanned.ItemIds.Count == 0)
            return;
        try
        {
            // Erst beim Aufruf auflösen: der OpenAPI-Export startet die Hosted Services ohne DB.
            var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
            var scheduler = services.GetRequiredService<IJobScheduler>();
            List<Guid> tops;
            await using (var db = await contexts.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false))
                tops = await MetadataRefreshJobHandler.TopLevelAsync(db, scanned.LibraryId, scanned.ItemIds, includeRemoved: true, CancellationToken.None)
                    .ConfigureAwait(false);
            if (tops.Count == 0)
                return;
            await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.MetadataRefresh, JobTargetTypes.Library, scanned.LibraryId,
                MetadataRefreshJobParameters.ForItems(tops)), CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Ein Fehler beim Einstellen darf den Scan nicht erreichen. Nachholen nur per Refresh der Bibliothek: Ein späterer Scan meldet unveränderte Items nicht.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogEnqueueFailed(logger, e, scanned.LibraryId);
        }
    }

    public void Dispose() => _subscription?.Dispose();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not queue metadata refresh for library {LibraryId}")]
    private static partial void LogEnqueueFailed(ILogger logger, Exception exception, Guid libraryId);
}

/// <summary>
/// Startschritt 15 (D54): <c>metadata-refresh</c> in <c>Interrupted</c> mit denselben <c>Parameters</c> neu einstellen,
/// außer nach einem Restore (<c>db.restored</c>) oder wenn es für dasselbe Ziel schon einen späteren Auftrag gibt.
/// </summary>
public sealed class MetadataRefreshRecovery(IDbContextFactory<SnugshelfDbContext> contexts) : IModuleJobRecovery
{
    public async Task RecoverAsync(IJobScheduler scheduler, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        List<Job> resume;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            resume = await db.Jobs.AsNoTracking()
                .Where(j => j.Kind == JobKinds.MetadataRefresh && j.State == JobState.Interrupted && j.Error != Data.Items.LibraryDeleteRecovery.DbRestored)
                .Where(j => !db.Jobs.Any(n => n.Kind == j.Kind && n.TargetType == j.TargetType && n.TargetId == j.TargetId && n.CreatedAt > j.CreatedAt))
                .OrderBy(j => j.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        }
        foreach (var job in resume)
            await scheduler.EnqueueAsync(new JobRequest(job.Kind, job.TargetType, job.TargetId, job.Parameters), cancellationToken).ConfigureAwait(false);
    }
}
