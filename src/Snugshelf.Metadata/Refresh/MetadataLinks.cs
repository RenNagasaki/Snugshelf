using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Providers;

namespace Snugshelf.Metadata.Refresh;

/// <summary>
/// Schreibt externe IDs und die n:m-Zuordnungen eines Items (Genre, Tag, Credit, Sammlung) in den Kontext des Aufrufers.
/// Stammzeilen werden über <c>NameKey</c> bzw. TMDB-ID wiederverwendet. Auch der Metadaten-Editor (<c>PATCH /items</c>) nutzt das.
/// </summary>
public static class MetadataLinks
{
    public static string Key(string name) => Core.Items.TextKeys.NameKey(name);

    /// <summary>Setzt die externen IDs auf <paramref name="wanted"/>. <c>true</c>, wenn sich etwas geändert hat (<c>ItemIdentityChanged</c>).</summary>
    public static async Task<bool> SetExternalIdsAsync(
        SnugshelfDbContext db, Guid itemId, IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> wanted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(wanted);
        var clean = wanted.Where(w => w.Key.Length is > 0 and <= ExternalId.MaxProviderLength && w.Value.Length is > 0 and <= ExternalId.MaxValueLength)
            .ToDictionary(w => w.Key, w => w.Value, StringComparer.Ordinal);
        if (clean.Count == before.Count && clean.All(w => before.TryGetValue(w.Key, out var v) && v == w.Value))
            return false;
        var rows = await db.ExternalIds.Where(e => e.ItemId == itemId).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var row in rows)
        {
            if (!clean.TryGetValue(row.Provider, out var value))
                db.ExternalIds.Remove(row);
            else
                row.Value = value;
        }
        foreach (var (provider, value) in clean.Where(c => rows.All(r => r.Provider != c.Key)))
            db.ExternalIds.Add(new ExternalId { ItemId = itemId, Provider = provider, Value = value });
        return true;
    }

    public static async Task SetGenresAsync(SnugshelfDbContext db, Guid itemId, IEnumerable<string> names, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var wanted = Distinct(names, Genre.MaxNameLength);
        var keys = wanted.Select(w => w.Key).ToList();
        var known = await db.Genres.Where(g => keys.Contains(g.NameKey)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = new List<Guid>();
        foreach (var (key, name) in wanted)
        {
            var genre = known.FirstOrDefault(g => g.NameKey == key) ?? db.Genres.Local.FirstOrDefault(g => g.NameKey == key);
            if (genre is null)
            {
                genre = new Genre { Name = name, NameKey = key };
                db.Genres.Add(genre);
            }
            ids.Add(genre.Id);
        }
        var links = await db.ItemGenres.Where(l => l.ItemId == itemId).ToListAsync(cancellationToken).ConfigureAwait(false);
        db.ItemGenres.RemoveRange(links.Where(l => !ids.Contains(l.GenreId)));
        foreach (var id in ids.Where(id => links.All(l => l.GenreId != id)))
            db.ItemGenres.Add(new ItemGenre { ItemId = itemId, GenreId = id });
    }

    public static async Task SetTagsAsync(SnugshelfDbContext db, Guid itemId, IEnumerable<string> names, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var wanted = Distinct(names, Tag.MaxNameLength);
        var keys = wanted.Select(w => w.Key).ToList();
        var known = await db.Tags.Where(t => keys.Contains(t.NameKey)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = new List<Guid>();
        foreach (var (key, name) in wanted)
        {
            var tag = known.FirstOrDefault(t => t.NameKey == key) ?? db.Tags.Local.FirstOrDefault(t => t.NameKey == key);
            if (tag is null)
            {
                tag = new Tag { Name = name, NameKey = key };
                db.Tags.Add(tag);
            }
            ids.Add(tag.Id);
        }
        var links = await db.ItemTags.Where(l => l.ItemId == itemId).ToListAsync(cancellationToken).ConfigureAwait(false);
        db.ItemTags.RemoveRange(links.Where(l => !ids.Contains(l.TagId)));
        foreach (var id in ids.Where(id => links.All(l => l.TagId != id)))
            db.ItemTags.Add(new ItemTag { ItemId = itemId, TagId = id });
    }

    /// <summary>At most this many credits per item are stored, by <see cref="CreditRecord.Order"/>.</summary>
    public const int MaxCredits = 200;

    /// <summary>The credits <see cref="SetCreditsAsync"/> stores, in its order.</summary>
    public static IEnumerable<CreditRecord> Stored(IEnumerable<CreditRecord> credits) => credits.OrderBy(c => c.Order).Take(MaxCredits);

    /// <summary>
    /// Ersetzt alle Credits des Items. <paramref name="people"/> merkt sich neue Personen über Items eines Laufs hinweg.
    /// <paramref name="photos"/>: stored photos by profile path (D162); a person whose photo file belongs to another path loses it.
    /// </summary>
    public static async Task SetCreditsAsync(
        SnugshelfDbContext db, Guid itemId, IReadOnlyList<CreditRecord> credits, Dictionary<string, Person> people,
        IReadOnlyDictionary<string, StoredImage>? photos, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(credits);
        ArgumentNullException.ThrowIfNull(people);
        await db.Credits.Where(c => c.ItemId == itemId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var order = 0;
        foreach (var credit in Stored(credits))
        {
            var name = credit.Name.Length > Person.MaxNameLength ? credit.Name[..Person.MaxNameLength] : credit.Name;
            var tmdbId = credit.TmdbId is { Length: > 0 and <= ExternalId.MaxValueLength } id ? id : null;
            var cacheKey = tmdbId is not null ? "t:" + tmdbId : "n:" + Key(name);
            if (!people.TryGetValue(cacheKey, out var person))
            {
                var nameKey = Key(name);
                person = tmdbId is not null
                    ? await db.People.FirstOrDefaultAsync(p => p.ProviderId == TransitionalCatalogue.TmdbProviderId && p.ProviderKey == tmdbId, cancellationToken).ConfigureAwait(false)
                    : await db.People.Where(p => p.NameKey == nameKey).OrderBy(p => p.ProviderKey != null).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
                if (person is null)
                {
                    person = new Person
                    {
                        Name = name, NameKey = nameKey, ProviderId = tmdbId is null ? null : TransitionalCatalogue.TmdbProviderId, ProviderKey = tmdbId,
                    };
                    db.People.Add(person);
                }
                people[cacheKey] = person;
            }
            if (credit.ProfilePath is { Length: > 0 and <= Person.MaxProfilePathLength } photo && person.ProfilePath != photo)
                person.ProfilePath = photo;
            SetPhoto(person, photos);
            var role = credit.Role is { Length: > Credit.MaxRoleLength } r ? r[..Credit.MaxRoleLength] : credit.Role;
            db.Credits.Add(new Credit { ItemId = itemId, PersonId = person.Id, Kind = credit.Kind, Role = role, Order = order++ });
        }
    }

    private static void SetPhoto(Person person, IReadOnlyDictionary<string, StoredImage>? photos)
    {
        if (person.ProfilePath is not { } path)
            return;
        if (photos is not null && photos.TryGetValue(path, out var stored))
        {
            person.PhotoPath = stored.Path;
            person.PhotoBlurHash = stored.BlurHash;
        }
        else if (person.PhotoPath is not null && person.PhotoPath != ImageStore.PersonPhotoPathFor(path))
        {
            person.PhotoPath = null;
            person.PhotoBlurHash = null;
        }
    }

    public static async Task SetCollectionAsync(SnugshelfDbContext db, Guid itemId, string name, string? tmdbId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(name);
        name = name.Trim();
        if (name.Length > Collection.MaxNameLength)
            name = name[..Collection.MaxNameLength];
        var key = Key(name);
        // Manual and smart collections (D155 (k)) share names freely; only TMDB/NFO rows are found and replaced here.
        var tmdbCollections = db.Collections.Where(c => c.Kind == CollectionKind.Provider);
        var providerId = tmdbId is null ? null : TransitionalCatalogue.TmdbProviderId;
        var collection = (tmdbId is not null
                ? await tmdbCollections.FirstOrDefaultAsync(c => c.ProviderId == providerId && c.ProviderKey == tmdbId, cancellationToken).ConfigureAwait(false)
                : await tmdbCollections.FirstOrDefaultAsync(c => c.NameKey == key, cancellationToken).ConfigureAwait(false))
            ?? db.Collections.Local.FirstOrDefault(c => c.Kind == CollectionKind.Provider
                && ((tmdbId != null && c.ProviderId == providerId && c.ProviderKey == tmdbId) || c.NameKey == key));
        if (collection is null)
        {
            collection = new Collection { Name = name, NameKey = key, ProviderId = providerId, ProviderKey = tmdbId, Kind = CollectionKind.Provider };
            db.Collections.Add(collection);
        }
        var links = await (from l in db.ItemCollections
                           join c in tmdbCollections on l.CollectionId equals c.Id
                           where l.ItemId == itemId
                           select l).ToListAsync(cancellationToken).ConfigureAwait(false);
        db.ItemCollections.RemoveRange(links.Where(l => l.CollectionId != collection.Id));
        if (links.All(l => l.CollectionId != collection.Id))
            db.ItemCollections.Add(new ItemCollection { ItemId = itemId, CollectionId = collection.Id });
    }

    private static List<KeyValuePair<string, string>> Distinct(IEnumerable<string> names, int maxLength) =>
        [.. names.Select(n => n.Trim()).Where(n => n.Length > 0).Select(n => n.Length > maxLength ? n[..maxLength] : n)
            .DistinctBy(Key).Take(100).Select(n => new KeyValuePair<string, string>(Key(n), n))];
}
