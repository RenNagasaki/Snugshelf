using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Metadata;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.Search;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.People;

namespace Snugshelf.Metadata.Collections;

/// <summary>
/// People of one library for the person filter of the grid and of smart collections (D155,
/// <c>GET /libraries/{id}/people</c>): people credited on movies and shows of the library the viewer sees, in the role
/// asked for (<see cref="PersonRoles"/>), counted per title. A name matches when every search word starts a word of it
/// (<c>Person.SearchKey</c>, like the person search). <c>ids</c> instead of a query names the people of chips already chosen.
/// </summary>
public sealed class LibraryPeopleService(IDbContextFactory<SnugshelfDbContext> contexts, PersonPhotoService photos, IItemKinds itemKinds)
{
    public const int MinQueryLength = 2;
    public const int MaxQueryLength = 100;
    public const int DefaultLimit = 20;
    public const int MaxLimit = 50;

    public async Task<ItemResult<IReadOnlyList<PersonHit>>> SearchAsync(ItemViewer viewer, Guid libraryId, string? query, IReadOnlyList<Guid>? ids, string? role, int? limit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (role is not null && !PersonRoles.IsKnown(role))
            return Invalid($"Unknown role '{role}' (cast, director).");
        var byIds = ids is { Count: > 0 };
        var text = query?.Trim() ?? "";
        if (byIds && ids!.Count > ItemQueries.MaxPersonFilters)
            return Invalid($"At most {ItemQueries.MaxPersonFilters} ids.");
        if (!byIds && text.Length is < MinQueryLength or > MaxQueryLength)
            return Invalid($"query must have {MinQueryLength} to {MaxQueryLength} characters, or name ids.");
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!(viewer.IsAdmin || viewer.LibraryIds.Contains(libraryId))
            || !await db.Libraries.AnyAsync(l => l.Id == libraryId && l.DeletingAt == null, cancellationToken).ConfigureAwait(false))
            return ItemResult<IReadOnlyList<PersonHit>>.Fail(StatusCodes.Status404NotFound, ItemService.LibraryNotFoundCode, "Library not found.");

        var people = db.People.AsNoTracking();
        if (byIds)
        {
            var wanted = ids!.Distinct().ToList();
            people = people.Where(p => wanted.Contains(p.Id));
        }
        else
        {
            var terms = SearchTerms.Split(text);
            if (terms.Count == 0)
                return new ItemResult<IReadOnlyList<PersonHit>>([], StatusCodes.Status200OK);
            foreach (var term in terms)
            {
                var pattern = " " + term;
                people = people.Where(p => p.SearchKey.Contains(pattern));
            }
        }
        var kinds = PersonRoles.KindsOf(role);
        var titleKinds = itemKinds.ListedTopLevel();
        var titles = db.VisibleItemsFor(viewer).Where(i => i.LibraryId == libraryId && titleKinds.Contains(i.Kind));
        var credited = await (from c in db.Credits
                              join i in titles on c.ItemId equals i.Id
                              where kinds.Contains(c.Kind) && people.Any(p => p.Id == c.PersonId)
                              select new { c.PersonId, c.ItemId })
            .Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        var counts = credited.GroupBy(c => c.PersonId).ToDictionary(g => g.Key, g => g.Count());
        var found = byIds
            ? await people.ToListAsync(cancellationToken).ConfigureAwait(false)
            : counts.Count == 0
                ? []
                : await LoadAsync(db, [.. counts.Keys], cancellationToken).ConfigureAwait(false);
        var generation = await TokenGenerations.OfAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        var take = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);
        return new ItemResult<IReadOnlyList<PersonHit>>(
            [.. found.OrderByDescending(p => counts.GetValueOrDefault(p.Id)).ThenBy(p => p.SearchKey, StringComparer.Ordinal).ThenBy(p => p.Id).Take(take)
                .Select(p => new PersonHit(p.Id, p.Name, photos.UrlFor(viewer.UserId, generation, p.Id, p.ProviderId, p.ProfilePath, p.PhotoPath), counts.GetValueOrDefault(p.Id)))],
            StatusCodes.Status200OK);
    }

    private static async Task<List<Person>> LoadAsync(SnugshelfDbContext db, List<Guid> ids, CancellationToken cancellationToken)
    {
        var found = new List<Person>();
        foreach (var chunk in ids.Chunk(500))
            found.AddRange(await db.People.AsNoTracking().Where(p => chunk.Contains(p.Id)).ToListAsync(cancellationToken).ConfigureAwait(false));
        return found;
    }

    private static ItemResult<IReadOnlyList<PersonHit>> Invalid(string message) =>
        ItemResult<IReadOnlyList<PersonHit>>.Fail(StatusCodes.Status400BadRequest, ItemErrors.FieldInvalid, message);
}
