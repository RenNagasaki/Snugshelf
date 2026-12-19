using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.IntegrationTests.Browse;

/// <summary>Ein Item für die Raster- und Home-Tests, mit allen Feldern, nach denen gefiltert und sortiert wird.</summary>
internal sealed record SeedItem(
    string Title,
    ItemKind? Kind = null,
    int? Year = null,
    int? Rating = null,
    DateOnly? ReleaseDate = null,
    DateTimeOffset? AddedAt = null,
    string[]? Genres = null,
    (int? Width, int? Height)[]? Versions = null,
    Guid? ParentId = null,
    int? Index = null,
    int? AgeRating = null,
    DateTimeOffset? RemovedAt = null);

/// <summary>Legt Items direkt in der DB an (wie der Scanner, ohne Dateien) und gibt Usern Zugriff.</summary>
internal static class BrowseSeed
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static readonly DateTimeOffset Base = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    public static async Task<List<Item>> AddAsync(ItemHost host, Guid libraryId, params SeedItem[] seeds)
    {
        await using var db = await host.ContextAsync();
        var genres = new Dictionary<string, Genre>(StringComparer.Ordinal);
        foreach (var existing in db.Genres)
            genres[existing.NameKey] = existing;
        var items = new List<Item>();
        foreach (var seed in seeds)
        {
            var added = seed.AddedAt ?? Base;
            var item = new Item
            {
                LibraryId = libraryId, Kind = seed.Kind ?? VideoKinds.Movie, Title = seed.Title, SortTitle = seed.Title, Year = seed.Year, Rating = seed.Rating,
                ReleaseDate = seed.ReleaseDate, AddedAt = added, CreatedAt = added, UpdatedAt = added, ParentId = seed.ParentId,
                IndexNumber = seed.Index, AgeRating = seed.AgeRating, EffectiveAgeRating = seed.AgeRating, RemovedAt = seed.RemovedAt,
            };
            db.Items.Add(item);
            foreach (var name in seed.Genres ?? [])
            {
                var key = MetadataLinks.Key(name);
                if (!genres.TryGetValue(key, out var genre))
                {
                    genre = new Genre { Name = name, NameKey = key };
                    genres[key] = genre;
                    db.Genres.Add(genre);
                }
                db.ItemGenres.Add(new ItemGenre { ItemId = item.Id, GenreId = genre.Id });
            }
            foreach (var (width, height) in seed.Versions ?? [])
                db.MediaVersions.Add(new MediaVersion { ItemId = item.Id, Width = width, Height = height });
            items.Add(item);
        }
        await db.SaveChangesAsync(Ct);
        return items;
    }

    public static async Task<Guid> UserAsync(ItemHost host, params Guid[] libraryIds)
    {
        var user = await host.AddUserAsync();
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds })).StatusCode);
        return user;
    }

    public static async Task StateAsync(ItemHost host, Guid userId, Guid itemId, bool watched = false, int? rating = null)
    {
        await using var db = await host.ContextAsync();
        db.UserItemStates.Add(new UserItemState { UserId = userId, ItemId = itemId, Watched = watched, Rating = rating });
        await db.SaveChangesAsync(Ct);
    }

    public static void InvalidateVisibility(ItemHost host) => host.Host.Services.GetRequiredService<IItemVisibilityCache>().InvalidateAll();
}
