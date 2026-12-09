using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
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
public sealed record DiscoverVideoView(string Key, string? Name, string Type, string? Language);

/// <summary>A person of the cast or crew with the local person id (<c>GET /people/{id}</c>).</summary>
public sealed record DiscoverCreditView(Guid PersonId, string Name, CreditKind Kind, string? Role, string? PhotoUrl);

/// <summary>
/// <c>GET /discover/{kind}/{tmdbId}/details</c>. <see cref="ContentRating"/> is the raw certification of the Discover region,
/// <see cref="AgeRating"/> its age level (<c>null</c> without a table for that country or for an unknown value),
/// <see cref="Rating"/> 0 to 100 like <see cref="DiscoverEntry.Rating"/>, <see cref="RuntimeMinutes"/> in minutes.
/// </summary>
public sealed record DiscoverDetailsView(
    DiscoverKind Kind, string TmdbId, string Title, string? OriginalTitle, int? Year, string? Tagline, string? Overview, IReadOnlyList<string> Genres,
    int? RuntimeMinutes, string? ContentRating, int? AgeRating, int? Rating, int VoteCount, string? PosterUrl, string? BackdropUrl,
    IReadOnlyList<DiscoverImageView> Gallery, IReadOnlyList<DiscoverVideoView> Trailers, IReadOnlyList<DiscoverCreditView> Cast,
    IReadOnlyList<DiscoverCreditView> Crew, Guid? ItemId, bool Watchlist, Availability Availability);

public sealed partial class DiscoverService
{
    private sealed record DetailsKey(DiscoverKind Kind, string TmdbId, string Language);

    private readonly ConcurrentDictionary<DetailsKey, (TmdbTitleDetails Details, DateTimeOffset ExpiresAt)> _details = new();

    /// <summary>
    /// The Discover detail page of a TMDB title (D149): TMDB part in the server language, cached for <see cref="CacheFor"/>; the
    /// listed people become local people (<see cref="DiscoverPeople"/>); <c>itemId</c>, <c>watchlist</c> and <c>availability</c>
    /// as in the lists. A title TMDB marks adult is not found.
    /// </summary>
    public async Task<ItemResult<DiscoverDetailsView>> DetailsAsync(ItemViewer viewer, DiscoverKind kind, string tmdbId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (!IsTmdbId(tmdbId) || !Enum.IsDefined(kind))
            return ItemResult<DiscoverDetailsView>.Fail(StatusCodes.Status400BadRequest, TmdbIdInvalidCode, "kind is movie or show, tmdbId a positive number.");
        if (tmdb.Client is not { } client)
            return Unavailable<DiscoverDetailsView>();
        tmdbId = tmdbId.Trim();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var language = MetadataLanguages.Resolve(null, await LibrarySettingKeys.ServerLanguageAsync(db, cancellationToken).ConfigureAwait(false));
        var region = RegionOf(language);
        var key = new DetailsKey(kind, tmdbId, language);
        var now = time.GetUtcNow();
        TmdbTitleDetails? details;
        if (_details.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
        {
            details = cached.Details;
        }
        else
        {
            try
            {
                details = await client.GetTitleDetailsAsync(kind, tmdbId, language, region, cancellationToken).ConfigureAwait(false);
            }
            catch (TmdbUnavailableException)
            {
                return Unavailable<DiscoverDetailsView>();
            }
            if (details is not null)
            {
                if (_details.Count >= MaxCached)
                    _details.Clear();
                _details[key] = (details, now + CacheFor);
            }
        }
        if (details is null || details.Adult)
            return ItemResult<DiscoverDetailsView>.Fail(StatusCodes.Status404NotFound, NotFoundCode, "TMDB does not know this title.");

        var people = await DiscoverPeople.UpsertAsync(db, [.. details.Cast, .. details.Crew], now, cancellationToken).ConfigureAwait(false);
        var entry = (await EntriesAsync(db, viewer,
            [(new TmdbDiscoverItem(kind, tmdbId, details.Title, details.Year, details.Overview, details.PosterPath, details.Rating), null)],
            true, cancellationToken).ConfigureAwait(false))[0];
        var generation = await TokenGenerations.OfAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);

        string? Sign(string? path, TmdbImageKind imageKind, string size) => posters.DiscoverUrlFor(viewer.UserId, generation, path, imageKind, size);
        DiscoverImageView Image(TmdbImage image, TmdbImageKind imageKind, string thumb, string large) =>
            new(imageKind, Sign(image.Path, imageKind, thumb)!, Sign(image.Path, imageKind, large)!, image.Width, image.Height);
        List<DiscoverCreditView> Credits(IEnumerable<TmdbCredit> credits) =>
            [.. credits.Where(c => people.ContainsKey(c.TmdbId))
                .Select(c => new DiscoverCreditView(people[c.TmdbId], c.Name, c.Kind, c.Role, posters.ProfileUrlFor(viewer.UserId, generation, c.ProfilePath)))];

        var age = details.Certification is { } certification && ages.HasTable(region) ? ages.Evaluate($"{region}:{certification}", region).Age : null;
        return new ItemResult<DiscoverDetailsView>(new DiscoverDetailsView(
            kind, tmdbId, details.Title, details.OriginalTitle, details.Year, details.Tagline, details.Overview, details.Genres, details.RuntimeMinutes,
            details.Certification, age, details.Rating, details.VoteCount,
            Sign(details.PosterPath, TmdbImageKind.Poster, TmdbImageSizes.W780),
            Sign(details.BackdropPath, TmdbImageKind.Backdrop, TmdbImageSizes.W1280),
            [.. details.Backdrops.Select(b => Image(b, TmdbImageKind.Backdrop, TmdbImageSizes.W300, TmdbImageSizes.W1280)),
                .. details.Posters.Select(p => Image(p, TmdbImageKind.Poster, TmdbImageSizes.W185, TmdbImageSizes.W780))],
            [.. details.Videos.Select(v => new DiscoverVideoView(v.Key, v.Name, v.Type, v.Language))],
            Credits(details.Cast), Credits(details.Crew),
            entry.ItemId, entry.Watchlist, entry.Availability!), StatusCodes.Status200OK);
    }
}
