using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.Data;

namespace Snugshelf.Integrations.Arr;

/// <summary>
/// Sends a request to the instance of its request target (D146, REQUESTS "Sending"). The existing entry comes first, so a
/// repeat after a timeout or a restart never adds twice. An existing entry changes only through field-level endpoints
/// (Radarr <c>movie/editor</c>, Sonarr <c>series/editor</c>, <c>seasonpass</c>, <c>episode/monitor</c>), never through a
/// GET-modify-PUT of the whole entry. Never throws because of the instance: every *arr error becomes a failed result.
/// </summary>
public sealed partial class ArrRequestSender(
    IDbContextFactory<SnugshelfDbContext> contexts,
    ArrInstanceConnections connections,
    ArrApi api,
    ILogger<ArrRequestSender> logger)
{
    /// <summary>
    /// The send of the request backend contract (decision 7): the same protocol, the profile, root folder and tags resolved
    /// from the overrides over the target settings as the request service resolves them.
    /// </summary>
    public Task<RequestSendResult> SendAsync(RequestSendContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var settings = ArrTargetSettings.Parse(context.TargetSettingsJson) ?? new ArrTargetSettings();
        var overrides = ArrRequestOverrides.Parse(context.OverridesJson) ?? new ArrRequestOverrides();
        return SendAsync(new ArrSendRequest(context.RequestId, context.Service.Id, context.Quality == ServiceRules.Uhd, context.IsAnime, context.UserId,
            context.UserName, context.CatalogueProviderId, context.CatalogueKey, context.AlternateIds, context.Seasons?.Select(s => s.Number).ToList(),
            settings, overrides, overrides.QualityProfileId ?? settings.QualityProfileId, overrides.RootFolderPath ?? settings.RootFolderPath,
            overrides.Tags ?? settings.Tags), cancellationToken);
    }

    private async Task<RequestSendResult> SendAsync(ArrSendRequest input, CancellationToken cancellationToken)
    {
        ExternalService? instance;
        List<int> standardProfiles;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            instance = await ArrServices.Of(db.ExternalServices.AsNoTracking()).SingleOrDefaultAsync(i => i.Id == input.ServiceId, cancellationToken)
                .ConfigureAwait(false);
            var standard = (await db.ExternalServiceTargets.AsNoTracking()
                    .Where(t => t.ServiceId == input.ServiceId && t.Quality == ExternalQuality.Standard)
                    .ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(ArrInstanceService.TargetSettingsOf).ToList();
            standardProfiles = [.. standard.Select(t => t.QualityProfileId), .. standard.Select(t => t.AnimeQualityProfileId).OfType<int>()];
        }
        if (instance is null)
            return RequestSendResult.Failed(RequestErrors.ArrInstanceGone, "The *arr instance of the request target no longer exists.");
        var connected = connections.Connect(instance);
        if (connected.Connection is not { } connection)
            return RequestSendResult.Failed(RequestErrors.ArrUnreachable, "The stored API key of the *arr instance cannot be decrypted.");

        var send = new Send(input, instance, connection, standardProfiles.ToHashSet());
        try
        {
            return connected.Kind == ArrKind.Radarr
                ? await SendMovieAsync(send, cancellationToken).ConfigureAwait(false)
                : await SendSeriesAsync(send, cancellationToken).ConfigureAwait(false);
        }
        catch (ArrApiException e)
        {
            LogFailed(logger, e, input.RequestId, instance.Id, e.Code);
            return e.HttpStatus is >= 400 and < 500
                ? RequestSendResult.Failed(RequestErrors.ArrRefused, e.Message)
                : RequestSendResult.Failed(RequestErrors.ArrUnreachable, e.Message);
        }
    }

    private async Task<RequestSendResult> SendMovieAsync(Send send, CancellationToken cancellationToken)
    {
        var (input, connection) = (send.Input, send.Connection);
        if (ArrRequestTitleIds.TmdbKey(CatalogueId.FromStored(input.CatalogueProvider, input.CatalogueKey)) is not { } tmdbKey
            || !int.TryParse(tmdbKey, NumberStyles.None, CultureInfo.InvariantCulture, out var tmdbId) || tmdbId <= 0)
            return RequestSendResult.Failed(RequestErrors.ArrRefused, "The request has no valid TMDB id.");

        var existing = await FindMovieAsync(connection, tmdbId, cancellationToken).ConfigureAwait(false);
        var userTag = await UserTagAsync(send, cancellationToken).ConfigureAwait(false);
        var profile = input.QualityProfileId;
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
                await api.CommandAsync(connection, new JsonObject { ["name"] = "MoviesSearch", ["movieIds"] = new JsonArray(existing.Id) }, cancellationToken).ConfigureAwait(false);
            return RequestSendResult.Sent(send.Instance.Id, ArrKeys.Format(existing.Id));
        }

        var movie = await api.LookupMovieAsync(connection, tmdbId, cancellationToken).ConfigureAwait(false);
        movie.Remove("id");
        movie["qualityProfileId"] = profile;
        movie["rootFolderPath"] = input.RootFolderPath;
        movie["tags"] = Tags(input.Tags, userTag);
        movie["minimumAvailability"] = MinimumAvailability(send.Settings.MinimumAvailability);
        movie["monitored"] = true;
        movie["addOptions"] = new JsonObject { ["searchForMovie"] = send.Settings.SearchOnAdd };
        return await AddAsync(send, () => api.AddMovieAsync(connection, movie, cancellationToken),
            async () => (await FindMovieAsync(connection, tmdbId, cancellationToken).ConfigureAwait(false))?.Id).ConfigureAwait(false);
    }

    private async Task<RequestSendResult> SendSeriesAsync(Send send, CancellationToken cancellationToken)
    {
        var (input, connection) = (send.Input, send.Connection);
        if (!int.TryParse(ArrRequestTitleIds.TvdbOf(input.AlternateIds), NumberStyles.None, CultureInfo.InvariantCulture, out var tvdbId) || tvdbId <= 0)
            return RequestSendResult.Failed(RequestErrors.ArrRefused, "The request has no valid TVDB id.");
        var requested = (input.Seasons ?? []).Distinct().Order().ToList();
        if (requested.Count == 0)
            return RequestSendResult.Failed(RequestErrors.ArrRefused, "The request names no season.");

        var existing = await FindSeriesAsync(connection, tvdbId, cancellationToken).ConfigureAwait(false);
        var (settings, overrides) = (send.Settings, send.Overrides);
        var anime = input.IsAnime && overrides.QualityProfileId is null;
        var profile = anime ? settings.AnimeQualityProfileId ?? input.QualityProfileId : input.QualityProfileId;
        if (existing is not null)
            return await UpdateSeriesAsync(send, existing, requested, profile, cancellationToken).ConfigureAwait(false);

        var lookup = (await api.LookupSeriesAsync(connection, tvdbId, cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(s => s["tvdbId"]?.GetValue<int>() == tvdbId);
        if (lookup is null)
            return RequestSendResult.Failed(RequestErrors.ArrRefused, $"The *arr instance does not know the TVDB id {tvdbId}.");
        var seasons = lookup["seasons"] as JsonArray ?? [];
        var known = seasons.OfType<JsonObject>().Select(s => s["seasonNumber"]!.GetValue<int>()).ToHashSet();
        if (UnknownSeason(requested, known) is { } unknown)
            return unknown;

        var userTag = await UserTagAsync(send, cancellationToken).ConfigureAwait(false);
        foreach (var season in seasons.OfType<JsonObject>())
            season["monitored"] = requested.Contains(season["seasonNumber"]!.GetValue<int>());
        lookup.Remove("id");
        lookup["qualityProfileId"] = profile;
        lookup["rootFolderPath"] = anime && overrides.RootFolderPath is null ? settings.AnimeRootFolderPath ?? input.RootFolderPath : input.RootFolderPath;
        lookup["tags"] = Tags(anime && overrides.Tags is null && settings.AnimeTags.Count > 0 ? settings.AnimeTags : input.Tags, userTag);
        lookup["seasonFolder"] = settings.SeasonFolders ?? true;
        lookup["seriesType"] = SeriesType(input.IsAnime ? ArrSeriesType.Anime : settings.SeriesType ?? ArrSeriesType.Standard);
        lookup["monitored"] = true;
        // No "monitor": Sonarr then takes the legacy path that keeps the per-season flags (EpisodeMonitoredService).
        lookup["addOptions"] = new JsonObject
        {
            ["ignoreEpisodesWithFiles"] = true,
            ["ignoreEpisodesWithoutFiles"] = false,
            ["searchForMissingEpisodes"] = settings.SearchOnAdd,
            ["searchForCutoffUnmetEpisodes"] = false,
        };
        return await AddAsync(send, () => api.AddSeriesAsync(connection, lookup, cancellationToken),
            async () => (await FindSeriesAsync(connection, tvdbId, cancellationToken).ConfigureAwait(false))?.Id).ConfigureAwait(false);
    }

    private async Task<RequestSendResult> UpdateSeriesAsync(Send send, ArrSeries series, List<int> requested, int profile, CancellationToken cancellationToken)
    {
        var connection = send.Connection;
        var seasons = series.Seasons ?? [];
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
        return RequestSendResult.Sent(send.Instance.Id, ArrKeys.Format(series.Id));
    }

    /// <summary>TMDB and TVDB number seasons differently at times; a season Sonarr does not list fails the request.</summary>
    private static RequestSendResult? UnknownSeason(List<int> requested, IEnumerable<int> known)
    {
        var set = known.ToHashSet();
        return requested.Where(s => !set.Contains(s)).Select(s => (int?)s).FirstOrDefault() is { } season
            ? RequestSendResult.Failed(RequestErrors.SeasonUnknown, $"Season {season} is unknown to the *arr instance.")
            : null;
    }

    /// <summary>Posts the new entry. A timeout may come after *arr added it, so an unreachable answer looks once more.</summary>
    private async Task<RequestSendResult> AddAsync(Send send, Func<Task<JsonObject>> add, Func<Task<int?>> find)
    {
        try
        {
            var created = await add().ConfigureAwait(false);
            if (created["id"]?.GetValue<int>() is { } id and > 0)
                return RequestSendResult.Sent(send.Instance.Id, ArrKeys.Format(id));
        }
        catch (ArrApiException e) when (e.Code == ArrErrors.Unreachable)
        {
            LogRecheck(logger, e, send.Input.RequestId);
            if (await TryFindAsync(find).ConfigureAwait(false) is { } found)
                return RequestSendResult.Sent(send.Instance.Id, ArrKeys.Format(found));
            throw;
        }
        return await find().ConfigureAwait(false) is { } again
            ? RequestSendResult.Sent(send.Instance.Id, ArrKeys.Format(again))
            : RequestSendResult.Failed(RequestErrors.ArrRefused, "The *arr instance did not return the added entry.");
    }

    private static async Task<int?> TryFindAsync(Func<Task<int?>> find)
    {
        try
        {
            return await find().ConfigureAwait(false);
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
    private static bool UpgradesProfile(Send send, int current, int profile) =>
        send.Input.Is4K && current != profile && send.StandardProfiles.Contains(current);

    private async Task<ArrMovie?> FindMovieAsync(ArrConnection connection, int tmdbId, CancellationToken cancellationToken) =>
        (await api.GetMoviesByTmdbAsync(connection, tmdbId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(m => m.TmdbId == tmdbId);

    private async Task<ArrSeries?> FindSeriesAsync(ArrConnection connection, int tvdbId, CancellationToken cancellationToken) =>
        (await api.GetSeriesByTvdbAsync(connection, tvdbId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(s => s.TvdbId == tvdbId);

    /// <summary>The user tag of the request target (looked up once per send by exact label, created when missing).</summary>
    private async Task<int?> UserTagAsync(Send send, CancellationToken cancellationToken)
    {
        if (!send.Settings.TagRequestsWithUser)
            return null;
        if (send.UserTag is { } known)
            return known;
        var label = RequestTagLabel.For(send.Input.UserId, send.Input.UserName);
        var tags = await api.GetTagsAsync(send.Connection, cancellationToken).ConfigureAwait(false);
        var tag = tags.FirstOrDefault(t => string.Equals(t.Label, label, StringComparison.OrdinalIgnoreCase))?.Id
            ?? (await api.AddTagAsync(send.Connection, label, cancellationToken).ConfigureAwait(false))["id"]!.GetValue<int>();
        send.UserTag = tag;
        return tag;
    }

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

    /// <summary>What one send needs, from the request service's input or the backend context alike.</summary>
    private sealed record ArrSendRequest(
        Guid RequestId,
        Guid ServiceId,
        bool Is4K,
        bool IsAnime,
        Guid UserId,
        string UserName,
        string CatalogueProvider,
        string CatalogueKey,
        IReadOnlyDictionary<string, string>? AlternateIds,
        IReadOnlyList<int>? Seasons,
        ArrTargetSettings Settings,
        ArrRequestOverrides Overrides,
        int QualityProfileId,
        string RootFolderPath,
        IReadOnlyList<int> Tags);

    private sealed class Send(ArrSendRequest input, ExternalService instance, ArrConnection connection, HashSet<int> standardProfiles)
    {
        public ArrTargetSettings Settings => Input.Settings;

        public ArrRequestOverrides Overrides => Input.Overrides;

        public ArrSendRequest Input { get; } = input;

        public ExternalService Instance { get; } = instance;

        public ArrConnection Connection { get; } = connection;

        public HashSet<int> StandardProfiles { get; } = standardProfiles;

        public int? UserTag { get; set; }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Request {RequestId}: sending to *arr instance {InstanceId} failed ({Code})")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid requestId, Guid instanceId, string code);

    [LoggerMessage(Level = LogLevel.Information, Message = "Request {RequestId}: adding timed out, looking for the entry once more")]
    private static partial void LogRecheck(ILogger logger, Exception exception, Guid requestId);
}
