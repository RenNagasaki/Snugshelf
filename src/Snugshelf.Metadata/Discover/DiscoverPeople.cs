using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.Metadata.Discover;

/// <summary>
/// People of a Discover detail page as local <see cref="Person"/> rows (D149), so the cast opens person pages. Inserts only
/// missing people (by the title's provider id and the person key in <see cref="Person.ProviderId"/>, <see cref="Person.ProviderKey"/>), never renames a row, fills <see cref="Person.ProfilePath"/>
/// only where it is empty, and stamps <see cref="Person.CatalogueSeenAt"/> at most once per <see cref="StampEvery"/>; a repeat view within it writes nothing.
/// </summary>
internal static class DiscoverPeople
{
    public static readonly TimeSpan StampEvery = TimeSpan.FromDays(1);

    private const int IdChunk = 500;

    private sealed record Row(Guid Id, string? ProfilePath, DateTimeOffset? CatalogueSeenAt);

    /// <summary>Local person id per person key of <paramref name="credits"/> of provider <paramref name="providerId"/>.</summary>
    public static async Task<Dictionary<string, Guid>> UpsertAsync(
        SnugshelfDbContext db, string providerId, IReadOnlyList<CatalogueCredit> credits, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var wanted = credits.Where(c => c.PersonKey.Length is > 0 and <= ExternalId.MaxValueLength).DistinctBy(c => c.PersonKey, StringComparer.Ordinal)
            .ToDictionary(c => c.PersonKey, StringComparer.Ordinal);
        if (wanted.Count == 0)
            return new Dictionary<string, Guid>(StringComparer.Ordinal);
        var rows = await ReadAsync(db, providerId, wanted.Keys, cancellationToken).ConfigureAwait(false);
        var inserted = await InsertMissingAsync(db, providerId, wanted, rows, now, cancellationToken).ConfigureAwait(false);

        foreach (var (personKey, row) in rows)
        {
            if (row.ProfilePath is null && !inserted.Contains(personKey) && Photo(providerId, wanted[personKey]) is { } photo)
            {
                await db.People.Where(p => p.Id == row.Id && p.ProfilePath == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.ProfilePath, photo), cancellationToken).ConfigureAwait(false);
            }
        }

        var cutoff = now - StampEvery;
        var due = rows.Where(r => !inserted.Contains(r.Key) && (r.Value.CatalogueSeenAt is null || r.Value.CatalogueSeenAt < cutoff)).ToList();
        if (due.Count > 0)
        {
            var stamped = 0;
            foreach (var chunk in due.Select(r => r.Value.Id).Chunk(IdChunk))
            {
                stamped += await db.People.Where(p => chunk.Contains(p.Id) && (p.CatalogueSeenAt == null || p.CatalogueSeenAt < cutoff))
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.CatalogueSeenAt, now), cancellationToken).ConfigureAwait(false);
            }
            if (stamped < due.Count)
            {
                // Housekeeping may have deleted a credit-less person between the read and the stamp: insert it again.
                var dueIds = due.Select(r => r.Key).ToList();
                var still = await ReadAsync(db, providerId, dueIds, cancellationToken).ConfigureAwait(false);
                foreach (var gone in dueIds.Where(id => !still.ContainsKey(id)))
                    rows.Remove(gone);
                await InsertMissingAsync(db, providerId, wanted, rows, now, cancellationToken).ConfigureAwait(false);
            }
        }
        return rows.ToDictionary(r => r.Key, r => r.Value.Id, StringComparer.Ordinal);
    }

    /// <summary>
    /// Adds the people of <paramref name="wanted"/> missing in <paramref name="rows"/> and returns their keys, in one save.
    /// When a parallel first view wins the unique person key, the rows are read again and what is still missing is added one by one,
    /// each conflict of a single row being the committed row of the other view.
    /// </summary>
    private static async Task<HashSet<string>> InsertMissingAsync(
        SnugshelfDbContext db, string providerId, Dictionary<string, CatalogueCredit> wanted, Dictionary<string, Row> rows, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var inserted = new HashSet<string>(StringComparer.Ordinal);
        var missing = wanted.Keys.Where(id => !rows.ContainsKey(id)).ToList();
        if (missing.Count == 0)
            return inserted;
        var added = missing.Select(id => New(providerId, wanted[id], now)).ToList();
        db.People.AddRange(added);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            foreach (var person in added)
                Inserted(person);
            return inserted;
        }
        catch (Exception e) when (IsConflict(e))
        {
            db.ChangeTracker.Clear();
        }
        Merge(await ReadAsync(db, providerId, missing, cancellationToken).ConfigureAwait(false));
        foreach (var personKey in missing.Where(id => !rows.ContainsKey(id)))
        {
            var person = New(providerId, wanted[personKey], now);
            db.People.Add(person);
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                Inserted(person);
            }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                var found = await ReadAsync(db, providerId, [personKey], cancellationToken).ConfigureAwait(false);
                if (found.Count == 0)
                    throw;
                Merge(found);
            }
            db.ChangeTracker.Clear();
        }
        return inserted;

        void Inserted(Person person)
        {
            rows[person.ProviderKey!] = new Row(person.Id, person.ProfilePath, person.CatalogueSeenAt);
            inserted.Add(person.ProviderKey!);
        }

        void Merge(Dictionary<string, Row> found)
        {
            foreach (var (id, row) in found)
                rows[id] = row;
        }
    }

    // Npgsql reports a deadlock of two batch inserts as a transient failure, wrapped in an InvalidOperationException.
    private static bool IsConflict(Exception e) => e is DbUpdateException or InvalidOperationException { InnerException: DbUpdateException };

    private static Person New(string providerId, CatalogueCredit credit, DateTimeOffset now)
    {
        var name = credit.Name.Length > Person.MaxNameLength ? credit.Name[..Person.MaxNameLength] : credit.Name;
        return new Person
        {
            Name = name, NameKey = MetadataLinks.Key(name), ProviderId = providerId, ProviderKey = credit.PersonKey,
            ProfilePath = Photo(providerId, credit), CatalogueSeenAt = now,
        };
    }

    private static string? Photo(string providerId, CatalogueCredit credit) =>
        ProviderImageKeys.StoredOf(providerId, credit.PhotoKey) is { } stored && ProviderImageKeys.IsPersonPhoto(providerId, stored) ? stored : null;

    private static async Task<Dictionary<string, Row>> ReadAsync(SnugshelfDbContext db, string providerId, IEnumerable<string> personKeys, CancellationToken cancellationToken)
    {
        var rows = new Dictionary<string, Row>(StringComparer.Ordinal);
        foreach (var chunk in personKeys.Chunk(IdChunk))
        {
            var found = await db.People.AsNoTracking()
                .Where(p => p.ProviderId == providerId && p.ProviderKey != null && chunk.Contains(p.ProviderKey))
                .Select(p => new { p.ProviderKey, p.Id, p.ProfilePath, p.CatalogueSeenAt }).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var p in found)
                rows[p.ProviderKey!] = new Row(p.Id, p.ProfilePath, p.CatalogueSeenAt);
        }
        return rows;
    }
}
