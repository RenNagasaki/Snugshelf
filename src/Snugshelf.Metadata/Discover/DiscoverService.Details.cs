using Microsoft.AspNetCore.Http;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Providers;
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
    internal static DiscoverVideoView Of(CatalogueVideo video) => new(video.Key, video.Name, video.Type, video.Language);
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
    /// The Discover detail page of a catalogue title (D149): texts in the server language, trailers ranked by the viewer's
    /// trailer languages (D155 (3), <see cref="TrailerLanguages"/>), the provider part shared through
    /// <see cref="ITitleDetailsCache"/>; the listed people become local people of the title's provider
    /// (<see cref="DiscoverPeople"/>); <c>itemId</c>, <c>watchlist</c> and <c>availability</c> as in the lists. A title the
    /// provider marks adult is not found. Refusals in the order of <see cref="CatalogueAccess"/>.
    /// </summary>
    public async Task<ItemResult<DiscoverDetailsView>> DetailsAsync(ItemViewer viewer, DiscoverKind kind, CatalogueId catalogueId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (!Enum.IsDefined(kind))
            return Fail<DiscoverDetailsView>(CatalogueAccess.Invalid);
        var (provider, refusal) = await catalogue.ResolveAsync(catalogueId, cancellationToken).ConfigureAwait(false);
        if (provider is null)
            return Fail<DiscoverDetailsView>(refusal!);
        var providerId = catalogueId.Provider;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var (language, trailerLanguages) = await ViewerLanguages.OfAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        var region = CatalogueContent.RegionOf(language);
        var now = time.GetUtcNow();
        CatalogueTitleDetails? details;
        try
        {
            details = await detailsCache.GetAsync(providerId, provider, new CatalogueDetailsQuery
            {
                Key = catalogueId.Key, ContentKind = CatalogueContent.Of(kind), Language = language, RatingCountry = region, VideoLanguages = trailerLanguages,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (ProviderUnavailableException)
        {
            return Fail<DiscoverDetailsView>(CatalogueAccess.Unavailable);
        }
        if (details is null || details.Adult)
            return ItemResult<DiscoverDetailsView>.Fail(StatusCodes.Status404NotFound, NotFoundCode, "The catalogue does not know this title.");

        var people = await DiscoverPeople.UpsertAsync(db, providerId, [.. details.Cast, .. details.Crew], now, cancellationToken).ConfigureAwait(false);
        var title = details.Title;
        var entry = (await EntriesAsync(db, viewer,
            [(new DiscoverFound(kind, catalogueId, title.Title, title.Year, title.Summary, ProviderImageKeys.StoredOf(providerId, title.PosterKey), title.Rating), null)],
            true, cancellationToken).ConfigureAwait(false))[0];
        var generation = await TokenGenerations.OfAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);

        string? Sign(string? key, TmdbImageKind imageKind, string size) =>
            posters.DiscoverUrlFor(viewer.UserId, generation, providerId, ProviderImageKeys.StoredOf(providerId, key), imageKind, size);
        List<DiscoverCreditView> Credits(IEnumerable<CatalogueCredit> credits) =>
            [.. credits.Where(c => people.ContainsKey(c.PersonKey))
                .Select(c => new DiscoverCreditView(people[c.PersonKey], c.Name, CreditKindOf(c.Kind), c.Role,
                    posters.ProfileUrlFor(viewer.UserId, generation, providerId, ProviderImageKeys.StoredOf(providerId, c.PhotoKey))))];

        var age = details.ContentRating is { } certification && ages.HasTable(region) ? ages.Evaluate($"{region}:{certification}", region).Age : null;
        return new ItemResult<DiscoverDetailsView>(new DiscoverDetailsView(
            kind, catalogueId, title.Title, details.OriginalTitle, title.Year, details.Tagline, title.Summary, details.Genres, details.RuntimeMinutes,
            details.ContentRating, age, title.Rating, details.VoteCount,
            Sign(title.PosterKey, TmdbImageKind.Poster, TmdbImageSizes.W780),
            Sign(details.BackdropKey, TmdbImageKind.Backdrop, TmdbImageSizes.W1280),
            GalleryOf(details, Sign),
            [.. TrailerLanguages.Rank(details, trailerLanguages).Select(DiscoverVideoView.Of)],
            Credits(details.Cast), Credits(details.Crew),
            entry.ItemId, entry.Watchlist, entry.Availability!), StatusCodes.Status200OK);
    }

    /// <summary>A contract credit kind as the core's; an unknown kind counts as an actor.</summary>
    internal static CreditKind CreditKindOf(string kind) => kind switch
    {
        MetadataCreditKinds.Director => CreditKind.Director,
        MetadataCreditKinds.Writer => CreditKind.Writer,
        MetadataCreditKinds.Producer => CreditKind.Producer,
        _ => CreditKind.Actor,
    };

    /// <summary>Backdrops (thumb <c>w300</c>, large <c>w1280</c>), then posters (<c>w185</c>, <c>w780</c>), signed by <paramref name="sign"/>.</summary>
    internal static IReadOnlyList<DiscoverImageView> GalleryOf(CatalogueTitleDetails details, Func<string?, TmdbImageKind, string, string?> sign)
    {
        DiscoverImageView? Image(CatalogueImage image, TmdbImageKind imageKind, string thumb, string large) =>
            sign(image.Key, imageKind, thumb) is { } thumbUrl && sign(image.Key, imageKind, large) is { } url
                ? new(imageKind, thumbUrl, url, image.Width, image.Height)
                : null;
        return [.. details.Backdrops.Select(b => Image(b, TmdbImageKind.Backdrop, TmdbImageSizes.W300, TmdbImageSizes.W1280)).OfType<DiscoverImageView>(),
            .. details.Posters.Select(p => Image(p, TmdbImageKind.Poster, TmdbImageSizes.W185, TmdbImageSizes.W780)).OfType<DiscoverImageView>()];
    }
}
