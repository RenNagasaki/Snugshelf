using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr;

/// <summary>
/// Sends a request to the instance of its request target (D146, REQUESTS "Sending"). The existing entry comes first, so a
/// repeat after a timeout or a restart never adds twice. An existing entry changes only through field-level endpoints
/// (Radarr <c>movie/editor</c>, Sonarr <c>series/editor</c>, <c>seasonpass</c>, <c>episode/monitor</c>), never through a
/// GET-modify-PUT of the whole entry. Every *arr error, also the end of the budget, becomes a failed outcome with a code of
/// <see cref="ArrSendFailures"/>.
/// </summary>
internal sealed partial class ArrRequestSender(IAddonServices services, ArrApi api, ArrBudget budget, ILogger<ArrRequestSender> logger)
{
    public async Task<RequestSendOutcome> SendAsync(RequestSendContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!ArrKinds.TryParse(context.Service.Kind, out _))
            return InstanceGone();
        using var scope = budget.Start(ArrCallKind.Work, cancellationToken);
        try
        {
            return await scope.RunAsync(token => SendAsync(context, scope, token)).ConfigureAwait(false);
        }
        catch (AddonServiceException e) when (e.Code == AddonServiceCodes.NotFound)
        {
            return InstanceGone();
        }
        catch (ArrApiException e)
        {
            LogFailed(logger, e, context.RequestId, context.Service.Id, e.Code);
            return RequestSendOutcome.Failed(e.HttpStatus is >= 400 and < 500 ? ArrSendFailures.Refused : ArrSendFailures.Unreachable, e.Message);
        }
    }

    private async Task<RequestSendOutcome> SendAsync(RequestSendContext context, ArrBudgetScope scope, CancellationToken cancellationToken)
    {
        var instance = await ArrConnections.ConnectAsync(context.Service, services.ReadSecretAsync, cancellationToken).ConfigureAwait(false);
        if (instance.Connection is not { } connection)
            return RequestSendOutcome.Failed(ArrSendFailures.Unreachable, "The stored API key of the *arr instance cannot be decrypted.");
        var standardProfiles = context.Quality == ServiceRules.Uhd
            ? await StandardProfilesAsync(context.Service.Id, cancellationToken).ConfigureAwait(false)
            : [];
        var send = new Send(context, connection, scope, standardProfiles);
        return instance.Kind == ArrKind.Radarr
            ? await SendMovieAsync(send, cancellationToken).ConfigureAwait(false)
            : await SendSeriesAsync(send, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HashSet<int>> StandardProfilesAsync(Guid serviceId, CancellationToken cancellationToken)
    {
        var targets = await services.ListTargetsAsync(serviceId, cancellationToken).ConfigureAwait(false);
        var standard = targets.Where(t => t.Quality == ServiceRules.Standard).Select(t => ArrTargetSettings.Parse(t.SettingsJson)).OfType<ArrTargetSettings>().ToList();
        return [.. standard.Select(t => t.QualityProfileId), .. standard.Select(t => t.AnimeQualityProfileId).OfType<int>()];
    }

    private async Task<RequestSendOutcome> SendMovieAsync(Send send, CancellationToken cancellationToken)
    {
        var connection = send.Connection;
        if (!int.TryParse(ArrTitleIds.TmdbKey(send.Context.CatalogueProviderId, send.Context.CatalogueKey), NumberStyles.None, CultureInfo.InvariantCulture, out var tmdbId)
            || tmdbId <= 0)
            return RequestSendOutcome.Failed(ArrSendFailures.Refused, "The request has no valid TMDB id.");

        var existing = await FindMovieAsync(connection, tmdbId, cancellationToken).ConfigureAwait(false);
        var userTag = await UserTagAsync(send, cancellationToken).ConfigureAwait(false);
        var profile = send.QualityProfileId;
        if (existing is not null)
        {
            var editor = new JsonObject { ["movieIds"] = new JsonArray(existing.Id), ["monitored"] = true };
            if (UpgradesProfile(send, existing.QualityProfileId, profile))
            {
                editor["qualityProfileId"] = profile;
                editor["moveFiles"] = false;
            }
            AddUserTag(editor, userTag);
            await api.EditMoviesAsync(connection, editor, cancellationToken).ConfigureAwait(false);
            if (send.Settings.SearchOnAdd)
            {
                await api.CommandAsync(connection, new JsonObject { ["name"] = "MoviesSearch", ["movieIds"] = new JsonArray(existing.Id) }, cancellationToken)
                    .ConfigureAwait(false);
            }
            return Sent(existing.Id);
        }

        var movie = await api.LookupMovieAsync(connection, tmdbId, cancellationToken).ConfigureAwait(false);
        movie.Remove("id");
        movie["qualityProfileId"] = profile;
        movie["rootFolderPath"] = send.RootFolderPath;
        movie["tags"] = Tags(send.Tags, userTag);
        movie["minimumAvailability"] = MinimumAvailability(send.Settings.MinimumAvailability);
        movie["monitored"] = true;
        movie["addOptions"] = new JsonObject { ["searchForMovie"] = send.Settings.SearchOnAdd };
        return await AddAsync(send, token => api.AddMovieAsync(connection, movie, token),
            async token => (await FindMovieAsync(connection, tmdbId, token).ConfigureAwait(false))?.Id).ConfigureAwait(false);
    }

    private async Task<RequestSendOutcome> SendSeriesAsync(Send send, CancellationToken cancellationToken)
    {
        var (context, connection) = (send.Context, send.Connection);
        if (!int.TryParse(ArrTitleIds.TvdbOf(context.AlternateIds), NumberStyles.None, CultureInfo.InvariantCulture, out var tvdbId) || tvdbId <= 0)
            return RequestSendOutcome.Failed(ArrSendFailures.Refused, "The request has no valid TVDB id.");
        var requested = (context.Seasons ?? []).Select(s => s.Number).Distinct().Order().ToList();
        if (requested.Count == 0)
            return RequestSendOutcome.Failed(ArrSendFailures.Refused, "The request names no season.");

        var existing = await FindSeriesAsync(connection, tvdbId, cancellationToken).ConfigureAwait(false);
        var (settings, overrides) = (send.Settings, send.Overrides);
        var anime = context.IsAnime && overrides.QualityProfileId is null;
        var profile = anime ? settings.AnimeQualityProfileId ?? send.QualityProfileId : send.QualityProfileId;
        if (existing is not null)
            return await UpdateSeriesAsync(send, existing, requested, profile, cancellationToken).ConfigureAwait(false);

        var lookup = (await api.LookupSeriesAsync(connection, tvdbId, cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(s => Number(s["tvdbId"]) == tvdbId);
        if (lookup is null)
            return RequestSendOutcome.Failed(ArrSendFailures.Refused, $"The *arr instance does not know the TVDB id {tvdbId}.");
        var seasons = lookup["seasons"] as JsonArray ?? [];
        var known = seasons.OfType<JsonObject>().Select(s => Required(s, "seasonNumber")).ToHashSet();
        if (UnknownSeason(requested, known) is { } unknown)
            return unknown;

        var userTag = await UserTagAsync(send, cancellationToken).ConfigureAwait(false);
        foreach (var season in seasons.OfType<JsonObject>())
            season["monitored"] = requested.Contains(Required(season, "seasonNumber"));
        lookup.Remove("id");
        lookup["qualityProfileId"] = profile;
        lookup["rootFolderPath"] = anime && overrides.RootFolderPath is null ? settings.AnimeRootFolderPath ?? send.RootFolderPath : send.RootFolderPath;
        lookup["tags"] = Tags(anime && overrides.Tags is null && settings.AnimeTags.Count > 0 ? settings.AnimeTags : send.Tags, userTag);
        lookup["seasonFolder"] = settings.SeasonFolders ?? true;
        lookup["seriesType"] = SeriesType(context.IsAnime ? ArrSeriesType.Anime : settings.SeriesType ?? ArrSeriesType.Standard);
        lookup["monitored"] = true;
        // No "monitor": Sonarr then takes the legacy path that keeps the per-season flags (EpisodeMonitoredService).
        lookup["addOptions"] = new JsonObject
        {
            ["ignoreEpisodesWithFiles"] = true,
            ["ignoreEpisodesWithoutFiles"] = false,
            ["searchForMissingEpisodes"] = settings.SearchOnAdd,
            ["searchForCutoffUnmetEpisodes"] = false,
        };
        return await AddAsync(send, token => api.AddSeriesAsync(connection, lookup, token),
            async token => (await FindSeriesAsync(connection, tvdbId, token).ConfigureAwait(false))?.Id).ConfigureAwait(false);
    }

    private async Task<RequestSendOutcome> UpdateSeriesAsync(Send send, ArrSeries series, List<int> requested, int profile, CancellationToken cancellationToken)
    {
        var connection = send.Connection;
        var seasons = series.Seasons ?? [];
        if (seasons.GroupBy(s => s.SeasonNumber).FirstOrDefault(g => g.Skip(1).Any()) is { } twice)
            throw new ArrApiException(ArrErrors.BadResponse, $"The instance lists season {twice.Key} twice.");
        var known = seasons.ToDictionary(s => s.SeasonNumber, s => s.Monitored);
        if (UnknownSeason(requested, known.Keys) is { } unknown)
            return unknown;

        var userTag = await UserTagAsync(send, cancellationToken).ConfigureAwait(false);
        var upgrade = UpgradesProfile(send, series.QualityProfileId, profile);
        if (upgrade || userTag is not null)
        {
            var editor = new JsonObject { ["seriesIds"] = new JsonArray(series.Id) };
            if (upgrade)
            {
                editor["qualityProfileId"] = profile;
                editor["moveFiles"] = false;
            }
            AddUserTag(editor, userTag);
            await api.EditSeriesAsync(connection, editor, cancellationToken).ConfigureAwait(false);
        }

        var pass = new JsonObject
        {
            ["series"] = new JsonArray(new JsonObject
            {
                ["id"] = series.Id,
                ["monitored"] = true,
                ["seasons"] = new JsonArray([.. requested.Select(n => (JsonNode)new JsonObject { ["seasonNumber"] = n, ["monitored"] = true })]),
            }),
        };
        await api.SeasonPassAsync(connection, pass, cancellationToken).ConfigureAwait(false);

        // seasonpass without monitoringOptions leaves the episodes as they are (EpisodeMonitoredService).
        var episodes = await api.GetEpisodesAsync(connection, series.Id, cancellationToken).ConfigureAwait(false);
        var unmonitored = episodes.Where(e => requested.Contains(e.SeasonNumber) && !e.Monitored).Select(e => e.Id).Order().ToList();
        if (unmonitored.Count > 0)
            await api.PutEpisodesMonitoredAsync(connection, unmonitored, true, cancellationToken).ConfigureAwait(false);

        if (send.Settings.SearchOnAdd)
        {
            foreach (var season in requested.Where(s => upgrade || !known[s]))
            {
                await api.CommandAsync(connection, new JsonObject { ["name"] = "SeasonSearch", ["seriesId"] = series.Id, ["seasonNumber"] = season },
                    cancellationToken).ConfigureAwait(false);
            }
        }
        return Sent(series.Id);
    }

    /// <summary>TMDB and TVDB number seasons differently at times; a season Sonarr does not list fails the request.</summary>
    private static RequestSendOutcome? UnknownSeason(List<int> requested, IEnumerable<int> known)
    {
        var set = known.ToHashSet();
        return requested.Where(s => !set.Contains(s)).Select(s => (int?)s).FirstOrDefault() is { } season
            ? RequestSendOutcome.Failed(ArrSendFailures.SeasonUnknown, $"Season {season} is unknown to the *arr instance.")
            : null;
    }

    /// <summary>
    /// Posts the new entry. *arr may have added it although no answer came, so an unreachable answer looks once more, also after
    /// the end of the budget.
    /// </summary>
    private async Task<RequestSendOutcome> AddAsync(Send send, Func<CancellationToken, Task<JsonObject>> add, Func<CancellationToken, Task<int?>> find)
    {
        try
        {
            var created = await send.Scope.RunAsync(add).ConfigureAwait(false);
            if (Number(created["id"]) is { } id and > 0)
                return Sent(id);
        }
        catch (ArrApiException e) when (e.Code == ArrErrors.Unreachable)
        {
            LogRecheck(logger, e, send.Context.RequestId);
            if (await TryFindAsync(send, find).ConfigureAwait(false) is { } found)
                return Sent(found);
            throw;
        }
        return await send.Scope.RunInRestAsync(find).ConfigureAwait(false) is { } again
            ? Sent(again)
            : RequestSendOutcome.Failed(ArrSendFailures.Refused, "The *arr instance did not return the added entry.");
    }

    private static async Task<int?> TryFindAsync(Send send, Func<CancellationToken, Task<int?>> find)
    {
        try
        {
            return await send.Scope.RunInRestAsync(find).ConfigureAwait(false);
        }
        catch (ArrApiException)
        {
            return null;
        }
    }

    /// <summary>
    /// Only upward on a shared instance (D146): a 4K request moves an entry from the profile of a standard request target of
    /// the same instance to the 4K profile, never the other way.
    /// </summary>
    private static bool UpgradesProfile(Send send, int current, int profile) => current != profile && send.StandardProfiles.Contains(current);

    private async Task<ArrMovie?> FindMovieAsync(ArrConnection connection, int tmdbId, CancellationToken cancellationToken) =>
        (await api.GetMoviesByTmdbAsync(connection, tmdbId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(m => m.TmdbId == tmdbId);

    private async Task<ArrSeries?> FindSeriesAsync(ArrConnection connection, int tvdbId, CancellationToken cancellationToken) =>
        (await api.GetSeriesByTvdbAsync(connection, tvdbId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(s => s.TvdbId == tvdbId);

    /// <summary>The user tag of the request target (looked up by exact label, created when missing).</summary>
    private async Task<int?> UserTagAsync(Send send, CancellationToken cancellationToken)
    {
        if (!send.Settings.TagRequestsWithUser)
            return null;
        var label = RequestTagLabel.For(send.Context.UserId, send.Context.UserName);
        var tags = await api.GetTagsAsync(send.Connection, cancellationToken).ConfigureAwait(false);
        return tags.FirstOrDefault(t => string.Equals(t.Label, label, StringComparison.OrdinalIgnoreCase))?.Id
            ?? Required(await api.AddTagAsync(send.Connection, label, cancellationToken).ConfigureAwait(false), "id");
    }

    /// <summary>A whole number, <c>null</c> for anything else an instance puts there.</summary>
    private static int? Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    private static int Required(JsonObject resource, string field) =>
        Number(resource[field]) ?? throw new ArrApiException(ArrErrors.BadResponse, $"The instance sent an answer without a valid {field}.");

    private static void AddUserTag(JsonObject editor, int? userTag)
    {
        if (userTag is not { } tag)
            return;
        editor["tags"] = new JsonArray(tag);
        editor["applyTags"] = "add";
    }

    private static JsonArray Tags(IReadOnlyList<int> tags, int? userTag) =>
        new([.. tags.Append(userTag ?? 0).Where(t => t > 0).Distinct().Order().Select(t => (JsonNode)t)]);

    /// <summary><c>MovieStatusType</c> spelled as in the spec.</summary>
    private static string MinimumAvailability(ArrMinimumAvailability? value) => value switch
    {
        ArrMinimumAvailability.Announced => "announced",
        ArrMinimumAvailability.InCinemas => "inCinemas",
        _ => "released",
    };

    /// <summary><c>SeriesTypes</c> spelled as in the spec.</summary>
    private static string SeriesType(ArrSeriesType value) => value switch
    {
        ArrSeriesType.Daily => "daily",
        ArrSeriesType.Anime => "anime",
        _ => "standard",
    };

    private static RequestSendOutcome Sent(int entryId) => RequestSendOutcome.Sent(ArrKeys.Format(entryId));

    private static RequestSendOutcome InstanceGone() =>
        RequestSendOutcome.Failed(ArrSendFailures.InstanceGone, "The *arr instance of the request target no longer exists.");

    /// <summary>
    /// One send: profile, root folder and tags are the overrides over the target settings. <see cref="StandardProfiles"/> are the
    /// profiles of the service's standard targets, empty unless the request is UHD.
    /// </summary>
    private sealed class Send(RequestSendContext context, ArrConnection connection, ArrBudgetScope scope, HashSet<int> standardProfiles)
    {
        public RequestSendContext Context { get; } = context;

        public ArrConnection Connection { get; } = connection;

        public ArrBudgetScope Scope { get; } = scope;

        public HashSet<int> StandardProfiles { get; } = standardProfiles;

        public ArrTargetSettings Settings { get; } = ArrTargetSettings.Parse(context.TargetSettingsJson) ?? new ArrTargetSettings();

        public ArrRequestOverrides Overrides { get; } = ArrRequestOverrides.Parse(context.OverridesJson) ?? new ArrRequestOverrides();

        public int QualityProfileId => Overrides.QualityProfileId ?? Settings.QualityProfileId;

        public string RootFolderPath => Overrides.RootFolderPath ?? Settings.RootFolderPath;

        public IReadOnlyList<int> Tags => Overrides.Tags ?? Settings.Tags;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Request {RequestId}: sending to *arr instance {InstanceId} failed ({Code})")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid requestId, Guid instanceId, string code);

    [LoggerMessage(Level = LogLevel.Information, Message = "Request {RequestId}: no answer to the add, looking for the entry once more")]
    private static partial void LogRecheck(ILogger logger, Exception exception, Guid requestId);
}
