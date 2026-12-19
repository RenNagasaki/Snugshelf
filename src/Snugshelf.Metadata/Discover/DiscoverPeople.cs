using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.Metadata.Discover;

/// <summary>
/// People of a Discover detail page as local <see cref="Person"/> rows (D149), so the cast opens person pages. Inserts only
/// missing people (by TMDB key of <see cref="Person.ProviderKey"/>), never renames a row, fills <see cref="Person.ProfilePath"/>
/// only where it is empty, and stamps <see cref="Person.CatalogueSeenAt"/> at most once per <see cref="StampEvery"/>; a repeat view within it writes nothing.
/// </summary>
internal static class DiscoverPeople
{
    public static readonly TimeSpan StampEvery = TimeSpan.FromDays(1);

    private const int IdChunk = 500;

    private sealed record Row(Guid Id, string? ProfilePath, DateTimeOffset? CatalogueSeenAt);

    /// <summary>Local person id per TMDB id of <paramref name="credits"/>.</summary>
    public static async Task<Dictionary<string, Guid>> UpsertAsync(
        SnugshelfDbContext db, IReadOnlyList<TmdbCredit> credits, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var wanted = credits.Where(c => c.TmdbId.Length <= ExternalId.MaxValueLength).DistinctBy(c => c.TmdbId, StringComparer.Ordinal)
            .ToDictionary(c => c.TmdbId, StringComparer.Ordinal);
        if (wanted.Count == 0)
            return new Dictionary<string, Guid>(StringComparer.Ordinal);
        var rows = await ReadAsync(db, wanted.Keys, cancellationToken).ConfigureAwait(false);
        var inserted = await InsertMissingAsync(db, wanted, rows, now, cancellationToken).ConfigureAwait(false);

        foreach (var (tmdbId, row) in rows)
        {
            if (row.ProfilePath is null && !inserted.Contains(tmdbId) && Photo(wanted[tmdbId]) is { } photo)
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
                var still = await ReadAsync(db, dueIds, cancellationToken).ConfigureAwait(false);
                foreach (var gone in dueIds.Where(id => !still.ContainsKey(id)))
                    rows.Remove(gone);
                await InsertMissingAsync(db, wanted, rows, now, cancellationToken).ConfigureAwait(false);
            }
        }
        return rows.ToDictionary(r => r.Key, r => r.Value.Id, StringComparer.Ordinal);
    }

    /// <summary>
    /// Adds the people of <paramref name="wanted"/> missing in <paramref name="rows"/> and returns their TMDB ids, in one save.
    /// When a parallel first view wins the unique TMDB id, the rows are read again and what is still missing is added one by one,
    /// each conflict of a single row being the committed row of the other view.
    /// </summary>
    private static async Task<HashSet<string>> InsertMissingAsync(
        SnugshelfDbContext db, Dictionary<string, TmdbCredit> wanted, Dictionary<string, Row> rows, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var inserted = new HashSet<string>(StringComparer.Ordinal);
        var missing = wanted.Keys.Where(id => !rows.ContainsKey(id)).ToList();
        if (missing.Count == 0)
            return inserted;
        var added = missing.Select(id => New(wanted[id], now)).ToList();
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
        Merge(await ReadAsync(db, missing, cancellationToken).ConfigureAwait(false));
        foreach (var tmdbId in missing.Where(id => !rows.ContainsKey(id)))
        {
            var person = New(wanted[tmdbId], now);
            db.People.Add(person);
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                Inserted(person);
            }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                var found = await ReadAsync(db, [tmdbId], cancellationToken).ConfigureAwait(false);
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

    private static Person New(TmdbCredit credit, DateTimeOffset now)
    {
        var name = credit.Name.Length > Person.MaxNameLength ? credit.Name[..Person.MaxNameLength] : credit.Name;
        return new Person
        {
            Name = name, NameKey = MetadataLinks.Key(name), ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = credit.TmdbId,
            ProfilePath = Photo(credit), CatalogueSeenAt = now,
        };
    }

    private static string? Photo(TmdbCredit credit) =>
        credit.ProfilePath is { Length: <= Person.MaxProfilePathLength } path && TmdbClient.IsImagePath(path) ? path : null;

    private static async Task<Dictionary<string, Row>> ReadAsync(SnugshelfDbContext db, IEnumerable<string> tmdbIds, CancellationToken cancellationToken)
    {
        var rows = new Dictionary<string, Row>(StringComparer.Ordinal);
        foreach (var chunk in tmdbIds.Chunk(IdChunk))
        {
            var found = await db.People.AsNoTracking()
                .Where(p => p.ProviderId == TransitionalCatalogue.TmdbProviderId && p.ProviderKey != null && chunk.Contains(p.ProviderKey))
                .Select(p => new { p.ProviderKey, p.Id, p.ProfilePath, p.CatalogueSeenAt }).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var p in found)
                rows[p.ProviderKey!] = new Row(p.Id, p.ProfilePath, p.CatalogueSeenAt);
        }
        return rows;
    }
}
