using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Requests;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Providers.Tmdb;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Api;

/// <summary><c>/discover</c> (D127, D169): lists of the active catalogue providers and the watchlist of titles not yet on the shelf. Every signed-in user.</summary>
public static class DiscoverEndpoints
{
    public static RouteGroupBuilder MapDiscoverEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var discover = api.MapGroup("/discover").WithTags("Discover").RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        discover.MapGet("/", ListAsync)
            .WithName("discover")
            .Produces(StatusCodes.Status304NotModified)
            .WithSummary("A page of a catalogue list: provider + list = a list key of listDiscoverLists (category and kind are ignored then), or the legacy category = movies|shows|anime, list = trending|popular|nowPlaying|upcoming|topRated|onTheAir|airingToday|currentSeason, kind = show|movie (anime only, default show) of the TMDB catalogue; page 1 to 500.")
            .WithDescription("Titles and posters in the server language. itemId = a visible movie or show with this catalogue id, watchlist = on the own watchlist (at the item or as a wish). availability = state per quality (standard, uhd): available or partial from local versions in visible libraries (a show by its local episodes), requested from open requests of any user and from titles a Sonarr/Radarr instance with a request target already holds (monitored or complete, matched by the catalogue id or an alternate id such as tvdb), downloading with progress from the *arr queue of a request or a held title. Lists are cached for 30 minutes per server day. TMDB lists: onTheAir (TMDB tv/on_the_air, also what nowPlaying means for shows) and airingToday (tv/airing_today in Server:TimeZone) exist for shows and for anime with kind show (TMDB discover/tv with the anime filter: an episode within the next 7 days, or an episode on today's date in Server:TimeZone), a legacy triple without a TMDB list answers an empty page. currentSeason exists only for anime: the AniList current season (December counts as WINTER of the next year) by popularity, matched to TMDB through the Fribb/anime-lists mapping, else by a TMDB search for the English or romaji title with the exact start year; unmatched titles are left out, duplicates merged; one page, cached for 6 hours; AniList refusing (429) or unreachable gives 503 metadata.provider_unavailable. 400 request.invalid (unknown category, list or kind), 404 discover.not_found (provider not active or a list key it does not have; also a legacy triple while TMDB is not active), 409 feature.unavailable (no active catalogue provider, ADDONS.md 9.2; an unconfigured TMDB answered 503 before D169), 503 metadata.provider_unavailable (the provider is down).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        discover.MapGet("/lists", ListsAsync)
            .WithName("listDiscoverLists")
            .WithSummary("The lists of every active catalogue provider (D169 (6)), built-in providers first, then addon providers by id: per provider its id and label, per list its key, label, group key and label, content kind (movie|series), places (discover|library), library condition and, for TMDB lists, the legacy triple of GET /discover?category=&list=&kind=.")
            .WithDescription("Labels in the request language. libraryCondition: the list belongs to a library only when the library setting settingKey has the boolean value (an absent setting counts as false); null = every library of the content kind. A list with place discover belongs to the Discover page when its condition holds without any setting. No active provider answers an empty providers list.");
        discover.MapGet("/{kind}/{catalogueId}", TitleAsync)
            .WithName("discoverTitle")
            .Produces(StatusCodes.Status304NotModified)
            .WithSummary("One catalogue title for the request dialog (D146): title data, seasons with their state per quality, availability per quality, the viewer's request rights, remaining quota and whether a default request target exists per quality.")
            .WithDescription("kind = movie|show, catalogueId = <provider>:<key> (tmdb:603). Seasons and their state follow the exact rule: a season is available in a quality when every aired episode (TMDB air date up to today) has a local version of it; season 0 is listed but never counts for the title. Requested and downloading come from open requests of any user, from titles a Sonarr/Radarr instance with a request target already holds (matched by TMDB or TVDB id; a season only when it is held) and the *arr queue, on an instance shared by both qualities only for the requested or held one. Movie and show quota remaining are null when unlimited. 400 discover.id_invalid (malformed catalogueId or a key its provider refuses, such as a tmdb key that is no positive number), 404 discover.not_found (also a provider no catalogue serves or that is not active), 409 feature.unavailable (no active catalogue provider), 503 metadata.provider_unavailable.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        discover.MapGet("/{kind}/{catalogueId}/details", DetailsAsync)
            .WithName("discoverTitleDetails")
            .Produces(StatusCodes.Status304NotModified)
            .WithSummary("The Discover detail page of a catalogue title (D149): texts in the server language (English fallback), facts, gallery, trailers, cast and crew with local person ids, and itemId, watchlist and availability as in the Discover lists.")
            .WithDescription("kind = movie|show, catalogueId = <provider>:<key> (tmdb:603). contentRating is the raw certification of the Discover region (from the server language xx-YY the country YY, otherwise US), ageRating its age level (null when the country has no table or the value is unknown). rating 0 to 100 and voteCount from TMDB, runtimeMinutes from the movie runtime or the first episode run time of a show. posterUrl (w780), backdropUrl (w1280) and gallery (up to 20 backdrops with thumbUrl w300 and url w1280, then up to 10 posters with thumbUrl w185 and url w780) are signed Snugshelf URLs. trailers: YouTube trailers and teasers ranked by the viewer's trailer languages (audio language of the playback settings when set, server language, English, the original language; no language last), then official, then newest, at most 10; key is the YouTube video id. A client that embeds a trailer must send a Referer (YouTube refuses embeds without one; the WebUI uses referrerpolicy strict-origin-when-cross-origin on the youtube-nocookie.com frame). cast: up to 20 by TMDB order; crew: up to 10, movies directors then writers, shows the creators (kind writer, role Creator) first, then directors and writers by episode count, one entry per person with the jobs joined in role. Every listed person exists locally (personId for GET /people/{id}). TMDB data is cached for 30 minutes per set of trailer languages. 400 discover.id_invalid, 404 discover.not_found (also for a title the catalogue marks adult and a provider no catalogue serves or that is not active), 409 feature.unavailable (no active catalogue provider), 503 metadata.provider_unavailable.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        discover.MapGet("/watchlist", WishesAsync)
            .WithName("listWishes")
            .Produces(StatusCodes.Status304NotModified)
            .WithSummary("Own watchlist entries for titles that are in no visible library, newest first. A title that arrived in a library becomes the watchlist mark of its item (keeping the time) and leaves this list.");
        discover.MapPut("/watchlist", AddAsync)
            .WithName("addWish")
            .WithSummary("Put a catalogue title (kind, catalogueId tmdb:603) on the own watchlist. If it is in a visible library the item is marked (like PUT /items/{id}/state), otherwise a wish with title, year and poster from the catalogue is stored. Again keeps the time.")
            .WithDescription("400 discover.id_invalid (malformed catalogueId or a key its provider refuses, such as a tmdb key that is no positive number), 404 discover.not_found (the catalogue does not know it, or no active catalogue serves its provider), 409 feature.unavailable (no active catalogue provider), 503 metadata.provider_unavailable.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        discover.MapDelete("/watchlist/{kind}/{catalogueId}", RemoveAsync)
            .WithName("removeWish")
            .WithSummary("Remove an own wish (kind = movie|show, catalogueId tmdb:603). A missing wish is no error; the mark of an item goes through PUT /items/{id}/state.")
            .ProducesProblem(StatusCodes.Status400BadRequest);
        return api;
    }

    private static async Task<Results<Ok<DiscoverView>, StatusCodeHttpResult, ProblemHttpResult>> ListAsync(
        HttpContext context,
        ClaimsPrincipal user, ItemService items, DiscoverService discover, CancellationToken cancellationToken,
        string? category = null, string? list = null, string? kind = null, int page = 1, string? provider = null)
    {
        if (provider is not null)
        {
            if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(list))
                return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "provider needs a list key.",
                    text: ProblemText.Of("problems.request.invalid.discover_list_required"));
            if (await ViewerAsync(user, items, cancellationToken) is not { } listViewer)
                return ApiProblem.NotSignedIn();
            var found = await discover.ListAsync(listViewer, provider.Trim(), list.Trim(), page, cancellationToken);
            return found.Value is { } listView ? ImageEtag.Cached(context, listView) : ApiProblem.From(found);
        }
        if (!Enum.TryParse<DiscoverCategory>(category ?? nameof(DiscoverCategory.Movies), true, out var c) || !Enum.IsDefined(c)
            || !Enum.TryParse<DiscoverList>(list ?? nameof(DiscoverList.Trending), true, out var l) || !Enum.IsDefined(l)
            || !Enum.TryParse<DiscoverKind>(kind ?? nameof(DiscoverKind.Show), true, out var k) || !Enum.IsDefined(k))
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "Unknown category, list or kind.",
                text: ProblemText.Of("problems.request.invalid.discover_list_unknown"));
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await discover.ListAsync(viewer, c, l, k, page, cancellationToken);
        return result.Value is { } view ? ImageEtag.Cached(context, view) : ApiProblem.From(result);
    }

    private static async Task<Ok<DiscoverListsView>> ListsAsync(DiscoverService discover, CatalogueLabels labels, IRequestLanguage language, CancellationToken cancellationToken)
    {
        var lang = await language.GetAsync(cancellationToken);
        var providers = await discover.ListsAsync(cancellationToken);
        return TypedResults.Ok(new DiscoverListsView([.. providers.Select(p => new DiscoverProviderView(
            p.ProviderId,
            labels.Provider(lang, p.ProviderId, p.AddonId),
            [.. p.Lists.Select(l => new DiscoverListInfo(
                l.Key,
                labels.List(lang, p.ProviderId, p.AddonId, l.LabelKey),
                l.GroupKey,
                l.GroupKey is { } group ? labels.Group(lang, p.ProviderId, p.AddonId, group) : null,
                l.ContentKind,
                l.Places,
                l.LibraryFilter is { } filter ? new DiscoverLibraryCondition(filter.SettingKey, filter.Value) : null,
                DiscoverService.LegacyOf(p.ProviderId, l.Key)))]))]));
    }

    private static async Task<Results<Ok<DiscoverTitleView>, StatusCodeHttpResult, ProblemHttpResult>> TitleAsync(
        HttpContext context,
        string kind, string catalogueId, ClaimsPrincipal user, ItemService items, DiscoverService discover, CancellationToken cancellationToken)
    {
        if (!discover.TryParseTitle(kind, catalogueId, out var k, out var id))
            return InvalidTitle();
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await discover.TitleAsync(viewer, SnugshelfClaims.IsAdmin(user), k, id, cancellationToken);
        return result.Value is { } view ? ImageEtag.Cached(context, view) : ApiProblem.From(result);
    }

    private static async Task<Results<Ok<DiscoverDetailsView>, StatusCodeHttpResult, ProblemHttpResult>> DetailsAsync(
        HttpContext context,
        string kind, string catalogueId, ClaimsPrincipal user, ItemService items, DiscoverService discover, CancellationToken cancellationToken)
    {
        if (!discover.TryParseTitle(kind, catalogueId, out var k, out var id))
            return InvalidTitle();
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await discover.DetailsAsync(viewer, k, id, cancellationToken);
        return result.Value is { } view ? ImageEtag.Cached(context, view) : ApiProblem.From(result);
    }

    private static async Task<Results<Ok<IReadOnlyList<DiscoverEntry>>, StatusCodeHttpResult, ProblemHttpResult>> WishesAsync(
        HttpContext context, ClaimsPrincipal user, ItemService items, DiscoverService discover, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return ImageEtag.Cached(context, await discover.WishesAsync(viewer, cancellationToken));
    }

    private static async Task<Results<Ok<DiscoverEntry>, ProblemHttpResult>> AddAsync(
        WishRequest request, ClaimsPrincipal user, ItemService items, DiscoverService discover, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await discover.AddAsync(viewer, request, cancellationToken);
        return result.Value is { } entry ? TypedResults.Ok(entry) : ApiProblem.From(result);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> RemoveAsync(
        string kind, string catalogueId, ClaimsPrincipal user, DiscoverService discover, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        if (!discover.TryParseTitle(kind, catalogueId, out var k, out var id))
            return InvalidTitle();
        await discover.RemoveAsync(userId, k, id, cancellationToken);
        return TypedResults.NoContent();
    }

    private static ProblemHttpResult InvalidTitle() =>
        ApiProblem.Create(StatusCodes.Status400BadRequest, DiscoverService.IdInvalidCode, "kind is movie or show, catalogueId <provider>:<key> with a key its provider accepts.",
            text: ProblemText.Of("problems.discover.id_invalid.title"));

    private static async ValueTask<ItemViewer?> ViewerAsync(ClaimsPrincipal user, ItemService items, CancellationToken cancellationToken) =>
        SnugshelfClaims.UserId(user) is { } userId ? await items.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) : null;
}

/// <summary>Answer of <c>listDiscoverLists</c>: the active catalogue providers in order.</summary>
public sealed record DiscoverListsView(IReadOnlyList<DiscoverProviderView> Providers);

/// <summary>One active catalogue provider with its localized label and its lists.</summary>
public sealed record DiscoverProviderView(string Id, string Label, IReadOnlyList<DiscoverListInfo> Lists);

/// <summary>
/// One catalogue list: key for <c>GET /discover?provider=&amp;list=</c>, localized label, optional group, content kind
/// (<c>movie</c>|<c>series</c>), places (<c>discover</c>|<c>library</c>), library condition, and for TMDB lists the legacy triple.
/// </summary>
public sealed record DiscoverListInfo(
    string Key, string Label, string? Group, string? GroupLabel, string ContentKind, IReadOnlyList<string> Places,
    DiscoverLibraryCondition? LibraryCondition, LegacyDiscoverList? Legacy);

/// <summary>The library setting <see cref="SettingKey"/> must have the boolean <see cref="Value"/> (absent counts as false).</summary>
public sealed record DiscoverLibraryCondition(string SettingKey, bool Value);
