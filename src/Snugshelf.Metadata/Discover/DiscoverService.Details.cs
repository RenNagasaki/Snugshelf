using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Requests;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Providers;

namespace Snugshelf.Metadata.Discover;

/// <summary>An image of the gallery: <see cref="ThumbUrl"/> for the row, <see cref="Url"/> for the large view; size of the original.</summary>
public sealed record DiscoverImageView(TmdbImageKind Kind, string ThumbUrl, string Url, int? Width, int? Height);

/// <summary>A YouTube trailer or teaser: <see cref="Key"/> is the YouTube video id.</summary>
public sealed record DiscoverVideoView(string Key, string? Name, string Type, string? Language)
{
    internal static DiscoverVideoView Of(TmdbVideo video) => new(video.Key, video.Name, video.Type, video.Language);
}

/// <summary>A person of the cast or crew with the local person id (<c>GET /people/{id}</c>).</summary>
public sealed record DiscoverCreditView(Guid PersonId, string Name, CreditKind Kind, string? Role, string? PhotoUrl);

/// <summary>
/// <c>GET /discover/{kind}/{catalogueId}/details</c>. <see cref="ContentRating"/> is the raw certification of the Discover region,
/// <see cref="AgeRating"/> its age level (<c>null</c> without a table for that country or for an unknown value),
/// <see cref="Rating"/> 0 to 100 like <see cref="DiscoverEntry.Rating"/>, <see cref="RuntimeMinutes"/> in minutes.
/// </summary>
public sealed record DiscoverDetailsView(
    DiscoverKind Kind, CatalogueId CatalogueId, string Title, string? OriginalTitle, int? Year, string? Tagline, string? Overview, IReadOnlyList<string> Genres,
    int? RuntimeMinutes, string? ContentRating, int? AgeRating, int? Rating, int VoteCount, string? PosterUrl, string? BackdropUrl,
    IReadOnlyList<DiscoverImageView> Gallery, IReadOnlyList<DiscoverVideoView> Trailers, IReadOnlyList<DiscoverCreditView> Cast,
    IReadOnlyList<DiscoverCreditView> Crew, Guid? ItemId, bool Watchlist, Availability Availability);

public sealed partial class DiscoverService
{
    /// <summary>
    /// The Discover detail page of a TMDB title (D149): texts in the server language, trailers ranked by the viewer's trailer
    /// languages (D155 (3), <see cref="TrailerLanguages"/>), TMDB part shared through <see cref="ITitleDetailsCache"/>; the
    /// listed people become local people (<see cref="DiscoverPeople"/>); <c>itemId</c>, <c>watchlist</c> and <c>availability</c>
    /// as in the lists. A title TMDB marks adult is not found.
    /// </summary>
    public async Task<ItemResult<DiscoverDetailsView>> DetailsAsync(ItemViewer viewer, DiscoverKind kind, CatalogueId catalogueId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var check = TransitionalCatalogue.CheckTitle(catalogueId);
        if (check == CatalogueTitleCheck.Invalid || !Enum.IsDefined(kind))
            return ItemResult<DiscoverDetailsView>.Fail(StatusCodes.Status400BadRequest, IdInvalidCode, "kind is movie or show, catalogueId tmdb:<positive number>.");
        if (check == CatalogueTitleCheck.NotServed)
            return ItemResult<DiscoverDetailsView>.Fail(StatusCodes.Status404NotFound, NotFoundCode, "No catalogue serves this title.");
        if (tmdb.Client is not { } client)
            return Unavailable<DiscoverDetailsView>();
        var tmdbId = catalogueId.Key;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var (language, trailerLanguages) = await ViewerLanguages.OfAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        var region = RegionOf(language);
        var now = time.GetUtcNow();
        TmdbTitleDetails? details;
        try
        {
            details = await detailsCache.GetAsync(client, kind, tmdbId, language, region, trailerLanguages, cancellationToken).ConfigureAwait(false);
        }
        catch (TmdbUnavailableException)
        {
            return Unavailable<DiscoverDetailsView>();
        }
        if (details is null || details.Adult)
            return ItemResult<DiscoverDetailsView>.Fail(StatusCodes.Status404NotFound, NotFoundCode, "TMDB does not know this title.");

        var people = await DiscoverPeople.UpsertAsync(db, [.. details.Cast, .. details.Crew], now, cancellationToken).ConfigureAwait(false);
        var entry = (await EntriesAsync(db, viewer,
            [(new TmdbDiscoverItem(kind, tmdbId, details.Title, details.Year, details.Overview, details.PosterPath, details.Rating), null)],
            true, cancellationToken).ConfigureAwait(false))[0];
        var generation = await TokenGenerations.OfAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);

        string? Sign(string? path, TmdbImageKind imageKind, string size) => posters.DiscoverUrlFor(viewer.UserId, generation, path, imageKind, size);
        List<DiscoverCreditView> Credits(IEnumerable<TmdbCredit> credits) =>
            [.. credits.Where(c => people.ContainsKey(c.TmdbId))
                .Select(c => new DiscoverCreditView(people[c.TmdbId], c.Name, c.Kind, c.Role, posters.ProfileUrlFor(viewer.UserId, generation, c.ProfilePath)))];

        var age = details.Certification is { } certification && ages.HasTable(region) ? ages.Evaluate($"{region}:{certification}", region).Age : null;
        return new ItemResult<DiscoverDetailsView>(new DiscoverDetailsView(
            kind, catalogueId, details.Title, details.OriginalTitle, details.Year, details.Tagline, details.Overview, details.Genres, details.RuntimeMinutes,
            details.Certification, age, details.Rating, details.VoteCount,
            Sign(details.PosterPath, TmdbImageKind.Poster, TmdbImageSizes.W780),
            Sign(details.BackdropPath, TmdbImageKind.Backdrop, TmdbImageSizes.W1280),
            GalleryOf(details, Sign),
            [.. TrailerLanguages.Rank(details, trailerLanguages).Select(DiscoverVideoView.Of)],
            Credits(details.Cast), Credits(details.Crew),
            entry.ItemId, entry.Watchlist, entry.Availability!), StatusCodes.Status200OK);
    }

    /// <summary>Backdrops (thumb <c>w300</c>, large <c>w1280</c>), then posters (<c>w185</c>, <c>w780</c>), signed by <paramref name="sign"/>.</summary>
    internal static IReadOnlyList<DiscoverImageView> GalleryOf(TmdbTitleDetails details, Func<string?, TmdbImageKind, string, string?> sign)
    {
        DiscoverImageView Image(TmdbImage image, TmdbImageKind imageKind, string thumb, string large) =>
            new(imageKind, sign(image.Path, imageKind, thumb)!, sign(image.Path, imageKind, large)!, image.Width, image.Height);
        return [.. details.Backdrops.Select(b => Image(b, TmdbImageKind.Backdrop, TmdbImageSizes.W300, TmdbImageSizes.W1280)),
            .. details.Posters.Select(p => Image(p, TmdbImageKind.Poster, TmdbImageSizes.W185, TmdbImageSizes.W780))];
    }
}
