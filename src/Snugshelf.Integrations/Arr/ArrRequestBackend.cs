using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Integrations.Registries;
using Snugshelf.Integrations.Sync;

namespace Snugshelf.Integrations.Arr;

/// <summary>
/// The built-in request backend of one *arr kind (decision 6): Radarr takes <c>movie</c> titles of the <c>tmdb</c> catalogue,
/// Sonarr <c>series</c> titles of the <c>tmdb</c> catalogue with the required alternate id <c>tvdb</c> (decision 5). Every
/// member runs today's *arr code: the send is <see cref="ArrRequestSender"/>, entry states and the queue are the calls of the
/// request sync, the holdings are <see cref="ArrHoldings"/>, the quality is <see cref="ArrLibraryQuality"/>. A service the
/// backend does not know (deleted, another kind) and an *arr error answer as the service not answering.
/// </summary>
public sealed class ArrRequestBackend(
    ArrKind kind,
    IDbContextFactory<SnugshelfDbContext> contexts,
    ArrInstanceConnections connections,
    ArrEntryLoader loader,
    ArrApi api,
    ArrRequestSender sender,
    IOptions<RequestSyncOptions> options) : IBuiltInRequestBackend
{
    private const int MaxQueuePages = 100;

    private readonly string _contentKind = kind == ArrKind.Radarr ? ServiceRules.Movie : ServiceRules.Series;

    public string AddonId => ArrAddon.AddonId;

    public string Kind { get; } = ArrKinds.ToKey(kind);

    public IReadOnlyList<string> ContentKinds => [_contentKind];

    public IReadOnlyList<RequestCatalogueSupport> CatalogueSupport { get; } = kind == ArrKind.Radarr
        ? [new RequestCatalogueSupport(ServiceRules.Movie, [TransitionalCatalogue.TmdbProviderId], [], [])]
        : [new RequestCatalogueSupport(ServiceRules.Series, [TransitionalCatalogue.TmdbProviderId], [TransitionalCatalogue.TvdbProviderId],
            [TransitionalCatalogue.TvdbProviderId])];

    public bool SupportsAdvancedOptions => true;

    public RequestValidation ValidateTargetSettings(string settingsJson) => ArrTargetValidation.ValidateSettings(kind, settingsJson);

    public RequestValidation ValidateOverrides(string overridesJson) => ArrTargetValidation.ValidateOverrides(overridesJson);

    public BuiltInRefusal? ExplainOverrides(string overridesJson) => ArrTargetValidation.ExplainOverrides(overridesJson);

    /// <summary>Decision 15: active while a service of the kind has a target of the backend's content kind.</summary>
    public bool IsActive(IReadOnlyList<RequestServiceState> services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.Any(s => s.TargetCounts.GetValueOrDefault(_contentKind) > 0);
    }

    /// <summary>Profiles and tags by id, root folders by path (ordinal), like the request options of the request service.</summary>
    public async Task<RequestCallResult<RequestAdvancedOptions>?> GetAdvancedOptionsAsync(ServiceRecord service, string contentKind,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (await LoadAsync(service.Id, cancellationToken).ConfigureAwait(false) is not { } instance)
            return RequestCallResult<RequestAdvancedOptions>.Unavailable(ArrErrors.NotFound);
        if (instance.Connection is not { } connection)
            return RequestCallResult<RequestAdvancedOptions>.Unavailable(ArrErrors.ApiKeyUnreadable);
        try
        {
            var profiles = await api.GetQualityProfilesAsync(connection, cancellationToken).ConfigureAwait(false);
            var roots = await api.GetRootFoldersAsync(connection, cancellationToken).ConfigureAwait(false);
            var tags = await api.GetTagsAsync(connection, cancellationToken).ConfigureAwait(false);
            return RequestCallResult<RequestAdvancedOptions>.Ok(new RequestAdvancedOptions(
                [.. profiles.OrderBy(p => p.Id).Select(p => new RequestOption(p.Id, p.Name ?? string.Empty))],
                [.. roots.Select(r => r.Path).OfType<string>().Order(StringComparer.Ordinal)],
                [.. tags.OrderBy(t => t.Id).Select(t => new RequestOption(t.Id, t.Label ?? string.Empty))]));
        }
        catch (ArrApiException e)
        {
            return RequestCallResult<RequestAdvancedOptions>.Unavailable(e.Code);
        }
    }

    public async Task<RequestSendOutcome> SendAsync(RequestSendContext context, CancellationToken cancellationToken)
    {
        var result = await sender.SendAsync(context, cancellationToken).ConfigureAwait(false);
        return result.Success
            ? RequestSendOutcome.Sent(result.EntryKey!)
            : RequestSendOutcome.Failed(result.FailureCode!, result.Message ?? string.Empty);
    }

    /// <summary>
    /// One bulk call: a missing entry (or a key the *arr code did not write) is gone, an entry for which
    /// <see cref="ArrRequestSyncRules.ArrComplete"/> holds for the queried seasons is complete, any other incomplete.
    /// </summary>
    public async Task<RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>> GetEntryStatesAsync(ServiceRecord service,
        IReadOnlyList<RequestEntryQuery> entries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(entries);
        if (await LoadAsync(service.Id, cancellationToken).ConfigureAwait(false) is not { } instance)
            return RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>.Unavailable(ArrErrors.NotFound);
        ArrBulkEntries bulk;
        try
        {
            bulk = await loader.LoadResourcesAsync(instance, cancellationToken).ConfigureAwait(false);
        }
        catch (ArrApiException e)
        {
            return RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>.Unavailable(e.Code);
        }

        var movies = bulk.Movies.GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.First());
        var series = bulk.Series.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
        var states = new Dictionary<RequestEntryQuery, RequestEntryState>();
        foreach (var query in entries)
        {
            var entry = ArrKeys.TryParse(query.EntryKey, out var id) ? id : (int?)null;
            var movie = entry is { } m && instance.Kind == ArrKind.Radarr ? movies.GetValueOrDefault(m) : null;
            var show = entry is { } s && instance.Kind == ArrKind.Sonarr ? series.GetValueOrDefault(s) : null;
            if (movie is null && show is null)
            {
                states[query] = RequestEntryState.Gone;
                continue;
            }
            // ArrComplete reads only the kind and the seasons of a request.
            var request = new MediaRequest
            {
                CatalogueProvider = string.Empty,
                CatalogueKey = string.Empty,
                Title = string.Empty,
                Kind = query.ContentKind == ServiceRules.Movie ? DiscoverKind.Movie : DiscoverKind.Show,
                Seasons = query.Seasons?.ToList(),
            };
            states[query] = ArrRequestSyncRules.ArrComplete(request, movie, show) ? RequestEntryState.Complete : RequestEntryState.Incomplete;
        }
        return RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>.Ok(states);
    }

    /// <summary>
    /// The queue pages of the instance as the request sync reads them (the entry filter only while the id list stays short),
    /// one download per entry by <see cref="ArrRequestSyncRules.Downloads"/>; keys the *arr code did not write are skipped.
    /// </summary>
    public async Task<RequestCallResult<IReadOnlyList<RequestQueueEntry>>> GetQueueAsync(ServiceRecord service, IReadOnlyList<string> entryKeys,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(entryKeys);
        if (await LoadAsync(service.Id, cancellationToken).ConfigureAwait(false) is not { } instance)
            return RequestCallResult<IReadOnlyList<RequestQueueEntry>>.Unavailable(ArrErrors.NotFound);
        if (instance.Connection is not { } connection)
            return RequestCallResult<IReadOnlyList<RequestQueueEntry>>.Unavailable(ArrErrors.ApiKeyUnreadable);
        var ids = entryKeys.Select(k => ArrKeys.TryParse(k, out var id) ? id : (int?)null).OfType<int>().ToHashSet();
        var settings = options.Value;
        var filter = ids.Count <= settings.QueueFilterLimit ? ids.Order().ToList() : [];
        var records = new List<ArrQueueRecord>();
        try
        {
            for (var page = 1; page <= MaxQueuePages; page++)
            {
                var answer = await api.GetQueuePageAsync(connection, page, settings.QueuePageSize, filter, cancellationToken).ConfigureAwait(false);
                records.AddRange(answer.Records ?? []);
                if ((answer.Records?.Count ?? 0) == 0 || page * settings.QueuePageSize >= answer.TotalRecords)
                    break;
            }
        }
        catch (ArrApiException e)
        {
            return RequestCallResult<IReadOnlyList<RequestQueueEntry>>.Unavailable(e.Code);
        }
        return RequestCallResult<IReadOnlyList<RequestQueueEntry>>.Ok(
            [.. ArrRequestSyncRules.Downloads(service.Id, instance.Kind, records, ids).Select(d => new RequestQueueEntry(d.EntryKey, d.Progress, d.EstimatedCompletion))]);
    }

    public async Task<RequestCallResult<IReadOnlyList<RequestHolding>>> ListHoldingsAsync(ServiceRecord service, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (await LoadAsync(service.Id, cancellationToken).ConfigureAwait(false) is not { } instance)
            return RequestCallResult<IReadOnlyList<RequestHolding>>.Unavailable(ArrErrors.NotFound);
        try
        {
            var bulk = await loader.LoadResourcesAsync(instance, cancellationToken).ConfigureAwait(false);
            return RequestCallResult<IReadOnlyList<RequestHolding>>.Ok(ArrHoldings.From(bulk));
        }
        catch (ArrApiException e)
        {
            return RequestCallResult<IReadOnlyList<RequestHolding>>.Unavailable(e.Code);
        }
    }

    /// <summary>
    /// D148 (4) through <see cref="ArrLibraryQuality.Of"/>: the quality key is the quality profile id, the profiles of sent
    /// and available UHD requests are their override profiles. A target whose settings do not parse still counts for the
    /// qualities of its service, with no profile to match. A key the *arr code did not write gives <c>null</c>.
    /// </summary>
    public string? HoldingQuality(HoldingQualityInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!ArrKeys.TryParse(input.QualityKey, out var profile))
            return null;
        var targets = input.Targets.Select(t =>
        {
            var parsed = ArrTargetSettings.Parse(t.SettingsJson);
            return new ArrTargetProfile(t.Quality == ServiceRules.Uhd, parsed?.QualityProfileId ?? 0, parsed?.AnimeQualityProfileId);
        }).ToList();
        var requested = input.UhdRequestOverrides.Select(o => ArrRequestOverrides.Parse(o)?.QualityProfileId).OfType<int>().Distinct().ToList();
        return ArrLibraryQuality.Of(targets, requested, profile) switch
        {
            true => ServiceRules.Uhd,
            false => ServiceRules.Standard,
            null => null,
        };
    }

    private async Task<ArrInstanceConnection?> LoadAsync(Guid serviceId, CancellationToken cancellationToken)
    {
        var key = Kind;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var service = await ArrServices.Of(db.ExternalServices.AsNoTracking())
            .SingleOrDefaultAsync(s => s.Id == serviceId && s.Kind == key, cancellationToken).ConfigureAwait(false);
        return service is null ? null : connections.Connect(service);
    }
}
