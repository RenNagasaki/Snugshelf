using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Providers;

namespace Snugshelf.Metadata.Refresh;

/// <summary>
/// Schreibt externe IDs und die n:m-Zuordnungen eines Items (Genre, Tag, Credit, Sammlung) in den Kontext des Aufrufers.
/// Stammzeilen werden über <c>NameKey</c> bzw. Anbieter und Schlüssel wiederverwendet. Auch der Metadaten-Editor (<c>PATCH /items</c>) nutzt das.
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

    /// <summary>The key of a stored person photo in the photo maps: its provider and stored form (D169 (13)).</summary>
    public static string PhotoKey(string providerId, string photo) => ProviderImageKeys.CacheSource(providerId, photo);

    /// <summary>
    /// Replaces all credits of the item. <paramref name="people"/> remembers new people across the items of a run; a credit
    /// with a person key finds its person by (provider, key), one without by name. <paramref name="photos"/>: stored photos by
    /// <see cref="PhotoKey"/> (D162); a person whose photo file belongs to another photo loses it.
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
            var provider = credit.Provider is { Length: > 0 and <= CatalogueId.MaxProviderLength } p ? p : null;
            var personKey = provider is not null && credit.PersonKey is { Length: > 0 and <= ExternalId.MaxValueLength } id ? id : null;
            var cacheKey = personKey is not null ? $"p:{provider}:{personKey}" : "n:" + Key(name);
            if (!people.TryGetValue(cacheKey, out var person))
            {
                var nameKey = Key(name);
                person = personKey is not null
                    ? await db.People.FirstOrDefaultAsync(x => x.ProviderId == provider && x.ProviderKey == personKey, cancellationToken).ConfigureAwait(false)
                    : await db.People.Where(x => x.NameKey == nameKey).OrderBy(x => x.ProviderKey != null).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
                if (person is null)
                {
                    person = new Person
                    {
                        Name = name, NameKey = nameKey, ProviderId = personKey is null ? null : provider, ProviderKey = personKey,
                    };
                    db.People.Add(person);
                }
                people[cacheKey] = person;
            }
            if (personKey is not null && credit.Photo is { Length: > 0 and <= Person.MaxProfilePathLength } photo && person.ProfilePath != photo)
                person.ProfilePath = photo;
            SetPhoto(person, photos);
            var role = credit.Role is { Length: > Credit.MaxRoleLength } r ? r[..Credit.MaxRoleLength] : credit.Role;
            db.Credits.Add(new Credit { ItemId = itemId, PersonId = person.Id, Kind = credit.Kind, Role = role, Order = order++ });
        }
    }

    private static void SetPhoto(Person person, IReadOnlyDictionary<string, StoredImage>? photos)
    {
        if (person.ProfilePath is not { } path || person.ProviderId is not { } provider)
            return;
        if (photos is not null && photos.TryGetValue(PhotoKey(provider, path), out var stored))
        {
            person.PhotoPath = stored.Path;
            person.PhotoBlurHash = stored.BlurHash;
        }
        else if (person.PhotoPath is not null && person.PhotoPath != ImageStore.PersonPhotoPathFor(provider, path))
        {
            person.PhotoPath = null;
            person.PhotoBlurHash = null;
        }
    }

    /// <summary>
    /// Links the item to its provider collection (D169 (15)): found by (<paramref name="providerId"/>, <paramref name="key"/>)
    /// when the provider names a key, else by name; other provider collections of the item are unlinked.
    /// </summary>
    public static async Task SetCollectionAsync(
        SnugshelfDbContext db, Guid itemId, string name, string? providerId, string? key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(name);
        name = name.Trim();
        if (name.Length > Collection.MaxNameLength)
            name = name[..Collection.MaxNameLength];
        var nameKey = Key(name);
        if (providerId is null || key is null)
            (providerId, key) = (null, null);
        // Manual and smart collections (D155 (k)) share names freely; only provider rows are found and replaced here.
        var providerCollections = db.Collections.Where(c => c.Kind == CollectionKind.Provider);
        var collection = (key is not null
                ? await providerCollections.FirstOrDefaultAsync(c => c.ProviderId == providerId && c.ProviderKey == key, cancellationToken).ConfigureAwait(false)
                : await providerCollections.FirstOrDefaultAsync(c => c.NameKey == nameKey, cancellationToken).ConfigureAwait(false))
            ?? db.Collections.Local.FirstOrDefault(c => c.Kind == CollectionKind.Provider
                && ((key != null && c.ProviderId == providerId && c.ProviderKey == key) || c.NameKey == nameKey));
        if (collection is null)
        {
            collection = new Collection { Name = name, NameKey = nameKey, ProviderId = providerId, ProviderKey = key, Kind = CollectionKind.Provider };
            db.Collections.Add(collection);
        }
        var links = await (from l in db.ItemCollections
                           join c in providerCollections on l.CollectionId equals c.Id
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
