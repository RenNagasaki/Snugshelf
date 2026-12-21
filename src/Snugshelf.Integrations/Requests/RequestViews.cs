using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.Social;
using Snugshelf.Integrations.Arr;

namespace Snugshelf.Integrations.Requests;

/// <summary>
/// Request views with a fixed number of queries per page (plus one per distinct owner for <c>visibleToYou</c>), and the
/// live request options of the request targets (advanced right). Never exposes a base URL or an API key.
/// </summary>
public sealed class RequestViews(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IItemVisibilityCache visibility,
    IRequestDownloads downloads,
    IDiscoverPosterUrls posters,
    ArrInstanceConnections connections,
    IItemKinds kinds,
    ArrApi api)
{
    public async Task<IReadOnlyList<RequestView>> BuildAsync(RequestActor actor, IReadOnlyList<MediaRequest> requests, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0)
            return [];
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var userIds = requests.Select(r => r.UserId).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).Select(u => new { u.Id, u.Name })
            .ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken).ConfigureAwait(false);
        var targetIds = requests.Select(r => r.TargetId).OfType<Guid>().Distinct().ToList();
        var targets = await db.ExternalServiceTargets.AsNoTracking().Where(t => targetIds.Contains(t.Id) || t.IsDefault)
            .Select(t => new { t.Id, t.Name, t.ContentKind, t.Quality, t.IsDefault }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var targetNames = targets.ToDictionary(t => t.Id, t => t.Name);
        var defaults = targets.Where(t => t.IsDefault).GroupBy(t => (t.ContentKind, t.Quality)).ToDictionary(g => g.Key, g => g.First().Name);
        var progress = await ProgressAsync(db, requests, cancellationToken).ConfigureAwait(false);
        var visible = await VisibleAsync(db, actor, requests, cancellationToken).ConfigureAwait(false);
        var posterUrls = await posters.SignAsync(actor.UserId, requests.Select(r => r.PosterPath is { } path ? new PosterRef(r.CatalogueProvider, path) : null), cancellationToken).ConfigureAwait(false);

        return [.. requests.Select(r =>
        {
            var fallback = r.TargetId is null;
            var targetName = r.TargetId is { } id
                ? targetNames.GetValueOrDefault(id)
                : defaults.GetValueOrDefault((RequestTargetKeys.ContentKindOf(r.Kind), RequestTargetKeys.QualityOf(r.Is4K)));
            var overrides = ArrRequestOverrides.Parse(r.TargetSettings);
            return new RequestView(
                r.Id, r.UserId, names.GetValueOrDefault(r.UserId), r.Kind, RequestTitleIds.Of(r), r.Title, r.Year,
                r.PosterPath is { } path ? posterUrls.GetValueOrDefault(new PosterRef(r.CatalogueProvider, path)) : null, r.Is4K, r.Seasons, r.Status, r.TargetId, targetName, fallback,
                overrides?.QualityProfileId, overrides?.RootFolderPath, overrides?.Tags is { } tags ? [.. tags] : null, r.FailureCode, r.DecidedByUserId, r.DecidedAt, r.DeclineReason, r.CreatedAt, r.SentAt,
                r.AvailableAt, progress.TryGetValue(r.Id, out var p) ? p : null, visible.Contains((r.UserId, r.Kind, RequestTitleIds.Of(r))), r.Version);
        })];
    }

    /// <summary>
    /// Download progress of sent requests from the queue snapshot. On a shared instance (D145) an entry's download belongs
    /// to its newest sent request only, as on Discover.
    /// </summary>
    private async Task<Dictionary<Guid, double>> ProgressAsync(SnugshelfDbContext db, IReadOnlyList<MediaRequest> requests, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, double>();
        var current = downloads.Current.GroupBy(d => (d.InstanceId, d.EntryId)).ToDictionary(g => g.Key, g => g.Max(d => d.Progress));
        var sent = requests.Select(r => (Request: r, Entry: SentEntry(r)))
            .Where(s => s.Entry is { } entry && current.ContainsKey(entry)).Select(s => (s.Request, Entry: s.Entry!.Value)).ToList();
        if (sent.Count == 0)
            return result;
        var instances = sent.Select(s => s.Entry.InstanceId).Distinct().ToList();
        var entries = sent.Select(s => s.Request.ExternalEntryKey!).Distinct().ToList();
        var owners = await db.MediaRequests.AsNoTracking()
            .Where(r => r.Status == MediaRequestStatus.Sent && r.ServiceId != null && instances.Contains(r.ServiceId.Value)
                && r.ExternalEntryKey != null && entries.Contains(r.ExternalEntryKey))
            .Select(r => new { r.Id, r.ServiceId, r.ExternalEntryKey, r.CreatedAt }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var newest = owners
            .Select(o => (o.Id, o.CreatedAt, Entry: ArrKeys.TryParse(o.ExternalEntryKey, out var entry) ? (o.ServiceId!.Value, entry) : ((Guid, int)?)null))
            .Where(o => o.Entry is not null)
            .GroupBy(o => o.Entry!.Value)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id).First().Id);
        foreach (var (request, entry) in sent)
        {
            if (newest.GetValueOrDefault(entry) == request.Id)
                result[request.Id] = Math.Round(Math.Clamp(current[entry], 0, 1), 3);
        }
        return result;
    }

    /// <summary>The (instance, entry) of a sent request, <c>null</c> when it has none or its entry key is not an *arr id.</summary>
    private static (Guid InstanceId, int EntryId)? SentEntry(MediaRequest request) =>
        request.Status == MediaRequestStatus.Sent && request.ServiceId is { } instance && ArrKeys.TryParse(request.ExternalEntryKey, out var entry)
            ? (instance, entry)
            : null;

    /// <summary>
    /// <c>visibleToYou</c>: whether the title is on the shelf in a library the requester can see (the actor's effective view
    /// for own requests). One query per distinct requester.
    /// </summary>
    private async Task<HashSet<(Guid, DiscoverKind, CatalogueId)>> VisibleAsync(
        SnugshelfDbContext db, RequestActor actor, IReadOnlyList<MediaRequest> requests, CancellationToken cancellationToken)
    {
        var result = new HashSet<(Guid, DiscoverKind, CatalogueId)>();
        foreach (var owner in requests.GroupBy(r => r.UserId))
        {
            ItemViewer? viewer = owner.Key == actor.UserId
                ? actor.IsAdmin ? ItemViewer.Admin(actor.UserId) : await visibility.GetViewerAsync(actor.UserId, allowAdmin: false, cancellationToken).ConfigureAwait(false)
                : await visibility.GetViewerAsync(owner.Key, cancellationToken).ConfigureAwait(false);
            if (viewer is null)
                continue;
            var providers = owner.Select(r => r.CatalogueProvider).Distinct().ToList();
            var keys = owner.Select(r => r.CatalogueKey).Distinct().ToList();
            var titleKinds = kinds.Titles();
            // A catalogue id joins its items over ExternalId of the same provider id (D166).
            var found = await (from e in db.ExternalIds
                               where providers.Contains(e.Provider) && keys.Contains(e.Value)
                               join i in db.VisibleItemsFor(viewer) on e.ItemId equals i.Id
                               where i.RemovedAt == null && titleKinds.Contains(i.Kind)
                               select new { e.Provider, e.Value, i.Kind }).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var row in found)
                result.Add((owner.Key, kinds.DiscoverKindOf(row.Kind)!.Value, CatalogueId.FromStored(row.Provider, row.Value)));
        }
        return result;
    }

    /// <summary>
    /// The request targets of a kind and quality, default first, with the live profiles, root folders and tags of their
    /// instances: one set of calls per instance; an instance that does not answer sets its code on its targets.
    /// </summary>
    public async Task<RequestOptions> OptionsAsync(DiscoverKind kind, bool is4K, CancellationToken cancellationToken)
    {
        List<ExternalServiceTarget> targets;
        Dictionary<Guid, ExternalService> instances;
        var (contentKind, quality) = (RequestTargetKeys.ContentKindOf(kind), RequestTargetKeys.QualityOf(is4K));
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            targets = await db.ExternalServiceTargets.AsNoTracking().Where(t => t.ContentKind == contentKind && t.Quality == quality)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var instanceIds = targets.Select(t => t.ServiceId).Distinct().ToList();
            instances = await ArrServices.Of(db.ExternalServices.AsNoTracking()).Where(i => instanceIds.Contains(i.Id))
                .ToDictionaryAsync(i => i.Id, cancellationToken).ConfigureAwait(false);
        }
        var live = new Dictionary<Guid, LiveOptions>();
        foreach (var instance in instances.Values.OrderBy(i => i.Id))
            live[instance.Id] = await LiveAsync(instance, cancellationToken).ConfigureAwait(false);
        return new RequestOptions([.. targets
            .OrderByDescending(t => t.IsDefault).ThenBy(t => t.Name, StringComparer.Ordinal).ThenBy(t => t.Id)
            .Select(t =>
            {
                var options = live.GetValueOrDefault(t.ServiceId) ?? LiveOptions.Failed(ArrErrors.NotFound);
                var settings = ArrInstanceService.TargetSettingsOf(t);
                return new RequestTargetOptions(t.Id, t.Name, t.IsDefault, settings.QualityProfileId, settings.RootFolderPath, [.. settings.Tags],
                    options.Profiles, options.RootFolders, options.Tags, options.Error);
            })]);
    }

    private sealed record LiveOptions(IReadOnlyList<ArrOption> Profiles, IReadOnlyList<string> RootFolders, IReadOnlyList<ArrOption> Tags, string? Error)
    {
        public static LiveOptions Failed(string code) => new([], [], [], code);
    }

    private async Task<LiveOptions> LiveAsync(ExternalService instance, CancellationToken cancellationToken)
    {
        if (connections.Connect(instance).Connection is not { } connection)
            return LiveOptions.Failed(ArrErrors.ApiKeyUnreadable);
        try
        {
            var profiles = await api.GetQualityProfilesAsync(connection, cancellationToken).ConfigureAwait(false);
            var roots = await api.GetRootFoldersAsync(connection, cancellationToken).ConfigureAwait(false);
            var tags = await api.GetTagsAsync(connection, cancellationToken).ConfigureAwait(false);
            return new LiveOptions(
                [.. profiles.OrderBy(p => p.Id).Select(p => new ArrOption(p.Id, p.Name ?? string.Empty))],
                [.. roots.Select(r => r.Path).OfType<string>().Order(StringComparer.Ordinal)],
                [.. tags.OrderBy(t => t.Id).Select(t => new ArrOption(t.Id, t.Label ?? string.Empty))],
                null);
        }
        catch (ArrApiException e)
        {
            return LiveOptions.Failed(e.Code);
        }
    }
}
