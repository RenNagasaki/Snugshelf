using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.Search;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Items;

namespace Snugshelf.Metadata.People;

/// <summary>Ein Treffer der Personensuche (D124). <see cref="ItemCount"/>: sichtbare Filme und Serien mit einer Rolle der Person.</summary>
public sealed record PersonHit(Guid Id, string Name, string? PhotoUrl, int ItemCount);

/// <summary>Seite einer Person (D124): sichtbare Filme und Serien mit einer Rolle, neueste zuerst.</summary>
public sealed record PersonView(Guid Id, string Name, string? PhotoUrl, IReadOnlyList<ItemCard> Items);

/// <summary>
/// Personen in Suche und Personenseite (D124). Gezählt werden nur Rollen (<see cref="CreditKind.Actor"/>) an Items, die der
/// Aufrufer über <c>VisibleItemsFor</c> sieht; eine Gastrolle in einer Episode zählt für ihre Serie, wenn er die Serie sieht.
/// Namen passen, wenn jedes Suchwort (<see cref="SearchTerms.Split"/>) ein Wort des Namens beginnt (<c>Person.SearchKey</c>).
/// </summary>
public sealed class PersonService(IDbContextFactory<SnugshelfDbContext> contexts, ItemService items, CandidatePosters posters)
{
    public const string NotFoundCode = "person.not_found";

    private const int IdChunk = 500;

    public async Task<IReadOnlyList<PersonHit>> SearchAsync(ItemViewer viewer, string query, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var terms = SearchTerms.Split(query);
        if (terms.Count == 0)
            return [];
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var people = db.People.AsNoTracking();
        foreach (var term in terms)
        {
            var pattern = " " + term;
            people = people.Where(p => p.SearchKey.Contains(pattern));
        }
        var acting = await ActingAsync(db, viewer, people.Select(p => p.Id), cancellationToken).ConfigureAwait(false);
        var counts = acting.GroupBy(a => a.PersonId).ToDictionary(g => g.Key, g => g.Count());
        if (counts.Count == 0)
            return [];
        var ids = counts.Keys.ToList();
        var found = new List<Person>();
        foreach (var chunk in ids.Chunk(IdChunk))
            found.AddRange(await db.People.AsNoTracking().Where(p => chunk.Contains(p.Id)).ToListAsync(cancellationToken).ConfigureAwait(false));
        var generation = await GenerationAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        return [.. found.OrderByDescending(p => counts[p.Id]).ThenBy(p => p.SearchKey, StringComparer.Ordinal).ThenBy(p => p.Id).Take(limit)
            .Select(p => new PersonHit(p.Id, p.Name, posters.ProfileUrlFor(viewer.UserId, generation, p.ProfilePath), counts[p.Id]))];
    }

    public async Task<ItemResult<PersonView>> GetAsync(ItemViewer viewer, Guid personId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var person = await db.People.AsNoTracking().SingleOrDefaultAsync(p => p.Id == personId, cancellationToken).ConfigureAwait(false);
        if (person is null)
            return NotFound();
        var topIds = (await ActingAsync(db, viewer, db.People.Where(p => p.Id == personId).Select(p => p.Id), cancellationToken).ConfigureAwait(false))
            .Select(a => a.TopId).Distinct().ToList();
        if (topIds.Count == 0)
            return NotFound();
        var order = new List<(Guid Id, int? Year, string SortKey)>();
        foreach (var chunk in topIds.Chunk(IdChunk))
        {
            order.AddRange((await db.VisibleItemsFor(viewer).Where(i => chunk.Contains(i.Id)).Select(i => new { i.Id, i.Year, i.SortKey })
                .ToListAsync(cancellationToken).ConfigureAwait(false)).Select(i => (i.Id, i.Year, i.SortKey)));
        }
        var sorted = order.OrderBy(i => i.Year is null).ThenByDescending(i => i.Year).ThenBy(i => i.SortKey, StringComparer.Ordinal).ThenBy(i => i.Id)
            .Select(i => i.Id).ToList();
        var cards = await items.CardsAsync(viewer, sorted, cancellationToken).ConfigureAwait(false);
        if (cards.Count == 0)
            return NotFound();
        var generation = await GenerationAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        return new ItemResult<PersonView>(
            new PersonView(person.Id, person.Name, posters.ProfileUrlFor(viewer.UserId, generation, person.ProfilePath), cards), StatusCodes.Status200OK);

        static ItemResult<PersonView> NotFound() => ItemResult<PersonView>.Fail(StatusCodes.Status404NotFound, NotFoundCode, "Person not found.");
    }

    /// <summary>
    /// Je Person die sichtbaren Filme und Serien, in denen sie spielt (ohne Doppel). Rollen an Episoden zählen für die Serie
    /// über die Staffel, beide müssen sichtbar sein.
    /// </summary>
    private static async Task<List<(Guid PersonId, Guid TopId)>> ActingAsync(
        SnugshelfDbContext db, ItemViewer viewer, IQueryable<Guid> personIds, CancellationToken cancellationToken)
    {
        var visible = db.VisibleItemsFor(viewer);
        var rows = await (from c in db.Credits
                          where c.Kind == CreditKind.Actor && personIds.Contains(c.PersonId)
                          join i in visible on c.ItemId equals i.Id
                          where i.Kind == ItemKind.Movie || i.Kind == ItemKind.Show || i.Kind == ItemKind.Episode
                          select new { c.PersonId, i.Id, i.Kind, i.ParentId })
            .Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        var seasonIds = rows.Where(r => r.Kind == ItemKind.Episode && r.ParentId is not null).Select(r => r.ParentId!.Value).Distinct().ToList();
        var showOfSeason = new Dictionary<Guid, Guid>();
        foreach (var chunk in seasonIds.Chunk(IdChunk))
        {
            foreach (var season in await visible.Where(i => chunk.Contains(i.Id) && i.Kind == ItemKind.Season && i.ParentId != null)
                         .Select(i => new { i.Id, i.ParentId }).ToListAsync(cancellationToken).ConfigureAwait(false))
                showOfSeason[season.Id] = season.ParentId!.Value;
        }
        var showIds = showOfSeason.Values.Distinct().ToList();
        var visibleShows = new HashSet<Guid>();
        foreach (var chunk in showIds.Chunk(IdChunk))
        {
            visibleShows.UnionWith(await visible.Where(i => chunk.Contains(i.Id) && i.Kind == ItemKind.Show).Select(i => i.Id)
                .ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        var result = new HashSet<(Guid, Guid)>();
        foreach (var row in rows)
        {
            if (row.Kind != ItemKind.Episode)
                result.Add((row.PersonId, row.Id));
            else if (row.ParentId is { } seasonId && showOfSeason.TryGetValue(seasonId, out var showId) && visibleShows.Contains(showId))
                result.Add((row.PersonId, showId));
        }
        return [.. result];
    }

    private static Task<long> GenerationAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken) =>
        db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.TokenGeneration).FirstOrDefaultAsync(cancellationToken);
}
