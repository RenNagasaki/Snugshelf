using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Notices;
using Snugshelf.Data;
using Snugshelf.Metadata.Providers;

namespace Snugshelf.Metadata.Refresh;

/// <summary>
/// Job <c>metadata-refresh</c> (Ziel = Bibliothek oder Item, D48, D62). Hält <c>scan:{lib}</c>, damit Scan und Refresh
/// nie dieselben Items zugleich schreiben. Je Item der obersten Ebene eine Transaktion. Danach
/// <c>ItemIdentityChanged</c> für alle Items mit geänderten externen IDs. War TMDB nicht erreichbar, bleiben die lokalen
/// Daten, eine <c>AdminNotice</c> meldet es (bei einem Wechsel der Episodenordnung <c>metadata.ordering_failed</c>:
/// die alte Zuordnung bleibt, kein Event). Nach dem Commit jedes Items verwirft er dessen geänderte
/// <c>EffectiveAgeRating</c> im Sichtbarkeits-Cache. Ein Lauf über die ganze Bibliothek (auch nach einem Wechsel von
/// <c>RatingCountry</c>, D66 Punkt 4) meldet Rohwerte ohne Treffer als <c>metadata.rating_unmapped</c> mit der Zahl der Items.
/// </summary>
public sealed partial class MetadataRefreshJobHandler(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IJobLock locks,
    MetadataRefresher refresher,
    IImageFiles images,
    IEventBus events,
    IAdminNotices notices,
    IItemVisibilityCache visibility,
    ILogger<MetadataRefreshJobHandler> logger) : IJobHandler
{
    public const string LibraryNotFoundCode = "library.not_found";
    public const string LibraryDeletingCode = "library.deleting";
    public const string FailedCode = "metadata.refresh_failed";
    public const string ProviderUnavailableNotice = "metadata.provider_unavailable";
    public const string OrderingFailedNotice = "metadata.ordering_failed";
    public const string RatingUnmappedNotice = "metadata.rating_unmapped";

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
            tops = requested is null
                ? await db.Items.AsNoTracking().Where(i => i.LibraryId == libraryId && i.ParentId == null && i.RemovedAt == null)
                    .OrderBy(i => i.SortTitle).ThenBy(i => i.Id).Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false)
                : await TopLevelAsync(db, libraryId, requested, includeRemoved: context.TargetType == JobTargetTypes.Item, cancellationToken).ConfigureAwait(false);
        }

        var changed = new List<Guid>();
        var providerFailed = false;
        var failures = 0;
        var unmapped = 0;
        for (var index = 0; index < tops.Count; index++)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var outcome = await RefreshOneAsync(library, tops[index], cancellationToken).ConfigureAwait(false);
                    changed.AddRange(outcome.IdentityChanged);
                    providerFailed |= outcome.ProviderFailed;
                    unmapped += outcome.UnmappedRatings;
                    images.Delete(outcome.ObsoleteImages);
                    if (outcome.VisibilityChanged.Count > 0)
                        visibility.InvalidateItems(outcome.VisibilityChanged);
                    break;
                }
                catch (DbUpdateException e) when (attempt < 2)
                {
                    // Gleichzeitig angelegte Stammzeilen (Genre, Person …) oder ein PATCH dazwischen: einmal frisch versuchen.
                    LogRetry(logger, e, tops[index]);
                }
                catch (Exception e) when (e is DbUpdateException or IOException or InvalidOperationException)
                {
                    failures++;
                    LogItemFailed(logger, e, tops[index]);
                    break;
                }
            }
            context.ReportProgress((index + 1d) / tops.Count);
        }

        if (changed.Count > 0)
            events.Publish(new ItemIdentityChanged(libraryId, changed));
        if (providerFailed)
        {
            await notices.RaiseAsync(AdminNoticeSeverity.Warning, parameters.OrderingChanged ? OrderingFailedNotice : ProviderUnavailableNotice,
                libraryId.ToString(), parameters.OrderingChanged
                    ? $"The new episode ordering of library {library.Name} could not be applied, TMDB was not reachable. Refresh the library again."
                    : $"TMDB was not reachable while refreshing library {library.Name}, local metadata was kept.",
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

    private async Task<RefreshOutcome> RefreshOneAsync(Library library, Guid itemId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var item = await db.Items.SingleOrDefaultAsync(i => i.Id == itemId, cancellationToken).ConfigureAwait(false);
        if (item is null)
            return RefreshOutcome.Empty;
        var outcome = await refresher.RefreshAsync(db, library, item, cancellationToken).ConfigureAwait(false);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    /// <summary>Die Items der obersten Ebene zu den genannten (Episode → Serie), ohne entfernte, außer ausdrücklich verlangt.</summary>
    internal static async Task<List<Guid>> TopLevelAsync(SnugshelfDbContext db, Guid libraryId, IReadOnlyList<Guid> ids, bool includeRemoved, CancellationToken cancellationToken)
    {
        var result = new HashSet<Guid>();
        var pending = ids.Distinct().ToList();
        for (var depth = 0; depth < 8 && pending.Count > 0; depth++)
        {
            var rows = await db.Items.AsNoTracking().Where(i => pending.Contains(i.Id) && i.LibraryId == libraryId)
                .Select(i => new { i.Id, i.ParentId, i.RemovedAt }).ToListAsync(cancellationToken).ConfigureAwait(false);
            pending = [];
            foreach (var row in rows)
            {
                if (row.ParentId is { } parent)
                    pending.Add(parent);
                else if (includeRemoved || row.RemovedAt is null)
                    result.Add(row.Id);
            }
            pending = [.. pending.Distinct()];
        }
        return [.. result];
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Refresh of item {ItemId} hit a write conflict, retrying")]
    private static partial void LogRetry(ILogger logger, Exception exception, Guid itemId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refresh of item {ItemId} failed")]
    private static partial void LogItemFailed(ILogger logger, Exception exception, Guid itemId);
}

/// <summary>
/// Abonnent von <c>ItemsScanned</c> (ARCHITECTURE §5 Schritt 4): stellt nur einen <c>metadata-refresh</c> der Bibliothek
/// mit den Items ein (Review E-4: kein Schreiben im Handler des Events). Wartende Aufträge werden zusammengeführt.
/// </summary>
public sealed partial class ItemsScannedSubscriber(IEventBus bus, IJobScheduler scheduler, ILogger<ItemsScannedSubscriber> logger) : IHostedService, IDisposable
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
            await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.MetadataRefresh, JobTargetTypes.Library, scanned.LibraryId,
                new MetadataRefreshJobParameters(scanned.ItemIds)), CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Ein Fehler beim Einstellen darf den Scan nicht erreichen, der nächste Scan oder Refresh holt es nach.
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

/// <summary>TMDB nur mit Schlüssel (<c>Metadata:TmdbApiKey</c> bzw. <c>_FILE</c>, ARCHITECTURE §9).</summary>
public sealed class TmdbClientProvider(SnugshelfSettings settings, TimeProvider time) : ITmdbClientProvider, IDisposable
{
    private readonly Lazy<(HttpClient? Http, TmdbClient? Client)> _client = new(() =>
    {
        if (string.IsNullOrWhiteSpace(settings.Metadata.TmdbApiKey))
            return (null, null);
        var http = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Snugshelf");
        return (http, new TmdbClient(http, settings.Metadata.TmdbApiKey, time));
    });

    public TmdbClient? Client => _client.Value.Client;

    public void Dispose()
    {
        if (_client.IsValueCreated)
            _client.Value.Http?.Dispose();
    }
}
