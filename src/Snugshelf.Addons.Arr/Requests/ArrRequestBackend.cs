using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr;

/// <summary>Sonarr takes <c>series</c> titles of the <c>tmdb</c> catalogue with the required alternate id <c>tvdb</c>.</summary>
internal sealed class SonarrRequestBackend(IAddonServices services, ArrEntryLoader loader, ArrApi api, ArrBudget budget, ArrRequestSender sender)
    : ArrRequestBackend(ArrKind.Sonarr, services, loader, api, budget, sender)
{
    public override IReadOnlyList<RequestCatalogueSupport> CatalogueSupport { get; } =
        [new RequestCatalogueSupport(ServiceRules.Series, [ArrNames.TmdbProviderId], [ArrNames.TvdbProviderId], [ArrNames.TvdbProviderId])];
}

/// <summary>Radarr takes <c>movie</c> titles of the <c>tmdb</c> catalogue.</summary>
internal sealed class RadarrRequestBackend(IAddonServices services, ArrEntryLoader loader, ArrApi api, ArrBudget budget, ArrRequestSender sender)
    : ArrRequestBackend(ArrKind.Radarr, services, loader, api, budget, sender)
{
    public override IReadOnlyList<RequestCatalogueSupport> CatalogueSupport { get; } =
        [new RequestCatalogueSupport(ServiceRules.Movie, [ArrNames.TmdbProviderId], [], [])];
}

/// <summary>
/// The request backend of one *arr kind (D146, D148). Every call has the budget of its <see cref="ArrCallKind"/>. A deleted
/// service, one of another kind, an unreadable API key and an *arr error answer as the service not answering.
/// </summary>
internal abstract class ArrRequestBackend(
    ArrKind kind, IAddonServices services, ArrEntryLoader loader, ArrApi api, ArrBudget budget, ArrRequestSender sender) : IRequestBackend
{
    public const int QueuePageSize = 100;

    /// <summary>Up to this many entry ids go into the queue filter; above it the whole queue is read.</summary>
    public const int QueueFilterLimit = 100;

    private const int MaxQueuePages = 100;

    private readonly string _contentKind = ArrKinds.ContentOf(kind);

    public IReadOnlyList<string> ContentKinds => [_contentKind];

    public abstract IReadOnlyList<RequestCatalogueSupport> CatalogueSupport { get; }

    public bool SupportsAdvancedOptions => true;

    public RequestValidation ValidateTargetSettings(string settingsJson) => Answer(ArrTargetValidation.ValidateSettings(kind, settingsJson));

    public RequestValidation ValidateOverrides(string overridesJson) => Answer(ArrTargetValidation.ValidateOverrides(overridesJson));

    /// <summary>Active while a service has a target of the backend's content kind.</summary>
    public bool IsActive(IReadOnlyList<RequestServiceState> services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.Any(s => s.TargetCounts.GetValueOrDefault(_contentKind) > 0);
    }

    /// <summary>Profiles and tags by id, root folders by path (ordinal).</summary>
    public async Task<RequestCallResult<RequestAdvancedOptions>?> GetAdvancedOptionsAsync(ServiceRecord service, string contentKind,
        CancellationToken cancellationToken) =>
        await ReadAsync(service, ArrCallKind.Options, async (instance, token) =>
        {
            var connection = Readable(instance);
            var profiles = await api.GetQualityProfilesAsync(connection, token).ConfigureAwait(false);
            var roots = await api.GetRootFoldersAsync(connection, token).ConfigureAwait(false);
            var tags = await api.GetTagsAsync(connection, token).ConfigureAwait(false);
            return new RequestAdvancedOptions(
                [.. profiles.OrderBy(p => p.Id).Select(p => new RequestOption(p.Id, p.Name ?? string.Empty))],
                [.. roots.Select(r => r.Path).OfType<string>().Order(StringComparer.Ordinal)],
                [.. tags.OrderBy(t => t.Id).Select(t => new RequestOption(t.Id, t.Label ?? string.Empty))]);
        }, cancellationToken).ConfigureAwait(false);

    public Task<RequestSendOutcome> SendAsync(RequestSendContext context, CancellationToken cancellationToken) =>
        sender.SendAsync(context, cancellationToken);

    /// <summary>
    /// One bulk call: a missing entry (or a key the *arr code did not write) is gone, an entry for which
    /// <see cref="ArrRequestSyncRules.ArrComplete"/> holds for the queried seasons is complete, any other incomplete.
    /// </summary>
    public Task<RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>> GetEntryStatesAsync(ServiceRecord service,
        IReadOnlyList<RequestEntryQuery> entries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return ReadAsync<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>(service, ArrCallKind.Work, async (instance, token) =>
        {
            var bulk = await loader.LoadResourcesAsync(instance, token).ConfigureAwait(false);
            var movies = bulk.Movies.GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.First());
            var series = bulk.Series.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
            var states = new Dictionary<RequestEntryQuery, RequestEntryState>();
            foreach (var query in entries)
            {
                var known = ArrKeys.TryParse(query.EntryKey, out var id);
                var movie = known ? movies.GetValueOrDefault(id) : null;
                var show = known ? series.GetValueOrDefault(id) : null;
                states[query] = movie is null && show is null ? RequestEntryState.Gone
                    : ArrRequestSyncRules.ArrComplete(query.ContentKind, query.Seasons, movie, show) ? RequestEntryState.Complete
                    : RequestEntryState.Incomplete;
            }
            return states;
        }, cancellationToken);
    }

    /// <summary>
    /// The queue pages of the instance (the entry filter only while the id list stays short), one download per entry by
    /// <see cref="ArrRequestSyncRules.Downloads"/>; keys the *arr code did not write are skipped.
    /// </summary>
    public Task<RequestCallResult<IReadOnlyList<RequestQueueEntry>>> GetQueueAsync(ServiceRecord service, IReadOnlyList<string> entryKeys,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entryKeys);
        return ReadAsync(service, ArrCallKind.Work, async (instance, token) =>
        {
            var connection = Readable(instance);
            var ids = entryKeys.Select(k => ArrKeys.TryParse(k, out var id) ? id : (int?)null).OfType<int>().ToHashSet();
            var filter = ids.Count <= QueueFilterLimit ? ids.Order().ToList() : [];
            var records = new List<ArrQueueRecord>();
            for (var page = 1; page <= MaxQueuePages; page++)
            {
                var answer = await api.GetQueuePageAsync(connection, page, QueuePageSize, filter, token).ConfigureAwait(false);
                records.AddRange(answer.Records ?? []);
                if ((answer.Records?.Count ?? 0) == 0 || page * QueuePageSize >= answer.TotalRecords)
                    break;
            }
            return ArrRequestSyncRules.Downloads(instance.Kind, records, ids);
        }, cancellationToken);
    }

    public Task<RequestCallResult<IReadOnlyList<RequestHolding>>> ListHoldingsAsync(ServiceRecord service, CancellationToken cancellationToken) =>
        ReadAsync(service, ArrCallKind.Work,
            async (instance, token) => ArrHoldings.From(await loader.LoadResourcesAsync(instance, token).ConfigureAwait(false)), cancellationToken);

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

    private async Task<RequestCallResult<T>> ReadAsync<T>(ServiceRecord service, ArrCallKind call,
        Func<ArrInstanceConnection, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (service.Kind != ArrKinds.ToKey(kind))
            return RequestCallResult<T>.Unavailable(ArrErrors.NotFound);
        try
        {
            return RequestCallResult<T>.Ok(await budget.RunAsync(call, async token =>
            {
                var instance = await ArrConnections.ConnectAsync(service, services.ReadSecretAsync, token).ConfigureAwait(false);
                return await read(instance, token).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false));
        }
        catch (AddonServiceException e) when (e.Code == AddonServiceCodes.NotFound)
        {
            return RequestCallResult<T>.Unavailable(ArrErrors.NotFound);
        }
        catch (ArrApiException e)
        {
            return RequestCallResult<T>.Unavailable(e.Code);
        }
    }

    private static ArrConnection Readable(ArrInstanceConnection instance) =>
        instance.Connection ?? throw new ArrApiException(ArrErrors.ApiKeyUnreadable, "The stored API key cannot be decrypted.");

    private static RequestValidation Answer(ArrValidation validation) => validation.Error is { } error
        ? RequestValidation.Invalid(error.Code, error.Message, error.Field, error.Variant, error.Arguments)
        : RequestValidation.Valid(validation.NormalizedJson!);
}
