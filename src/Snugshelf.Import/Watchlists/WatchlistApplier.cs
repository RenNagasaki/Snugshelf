using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Catalogue.Providers;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Data;
using Snugshelf.Data.Items;

namespace Snugshelf.Import.Watchlists;

/// <summary>A watchlist entry the import could not take: no local title and no catalogue id (report line).</summary>
public sealed record WatchlistSkipped(string Title, int? Year, DiscoverKind Kind);

/// <summary>Counters of one applied watchlist.</summary>
public sealed class WatchlistOutcome
{
    /// <summary>Local titles that got <c>WatchlistAddedAt</c> or an earlier one.</summary>
    public long OnShelf { get; set; }

    /// <summary>New <c>WatchlistWish</c> rows.</summary>
    public long Wishes { get; set; }

    /// <summary>Already on the watchlist with the same or an earlier date.</summary>
    public long Unchanged { get; set; }

    public List<WatchlistSkipped> Skipped { get; } = [];

    public void MergeInto(WatchlistOutcome total)
    {
        ArgumentNullException.ThrowIfNull(total);
        total.OnShelf += OnShelf;
        total.Wishes += Wishes;
        total.Unchanged += Unchanged;
        total.Skipped.AddRange(Skipped);
    }
}

/// <summary>
/// Writes an imported watchlist into one user (D155 (h)): a title the user sees in a library (by an identity key of the
/// library's metadata providers, keys in provider registry order, the oldest item wins like Discover) gets
/// <c>UserItemState.WatchlistAddedAt</c>, an earlier stored date stays; any other title with a catalogue id
/// (<see cref="ICatalogueProviderRegistry"/>, decision 18 of plan <c>m8-ext-import-feeds</c>) becomes a
/// <c>WatchlistWish</c> unless one exists; the rest is skipped. Idempotent, so a self-import needs no records. DryRun
/// counts without writing. <c>item-state</c> after the commit.
/// </summary>
public sealed class WatchlistApplier(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IItemVisibilityCache visibility,
    IEventBus bus,
    TimeProvider time,
    IItemKinds kinds,
    IMetadataProviderRegistry metadata,
    ICatalogueProviderRegistry catalogue)
{
    private const int Chunk = 500;

    public async Task<WatchlistOutcome> ApplyAsync(Guid userId, IReadOnlyList<WatchlistEntry> entries, bool dryRun, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entries);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await ApplyOnceAsync(userId, entries, dryRun, cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException) when (attempt < 3)
            {
                // A parallel watchlist change of the same user (unique row or wish): read again.
            }
        }
    }

    private async Task<WatchlistOutcome> ApplyOnceAsync(Guid userId, IReadOnlyList<WatchlistEntry> entries, bool dryRun, CancellationToken cancellationToken)
    {
        var outcome = new WatchlistOutcome();
        if (entries.Count == 0 || await visibility.GetViewerAsync(userId, cancellationToken).ConfigureAwait(false) is not { } viewer)
            return outcome;
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var local = await LocalItemsAsync(db, viewer, entries, cancellationToken).ConfigureAwait(false);
        var catalogueIds = new Dictionary<WatchlistEntry, CatalogueId>(ReferenceEqualityComparer.Instance);
        foreach (var entry in entries)
        {
            if (entry.CatalogueId(catalogue) is { } id)
                catalogueIds[entry] = id;
        }
        var itemIds = local.Values.Distinct().ToList();
        var rows = new Dictionary<Guid, UserItemState>();
        foreach (var chunk in itemIds.Chunk(Chunk))
        {
            foreach (var row in await db.UserItemStates.Where(s => s.UserId == userId && chunk.Contains(s.ItemId)).ToListAsync(cancellationToken).ConfigureAwait(false))
                rows[row.ItemId] = row;
        }
        var catalogueKeys = catalogueIds.Values.Select(id => id.Key).Distinct(StringComparer.Ordinal).ToList();
        var wishes = new HashSet<(DiscoverKind, CatalogueId)>();
        foreach (var chunk in catalogueKeys.Chunk(Chunk))
        {
            foreach (var wish in await db.WatchlistWishes.AsNoTracking().Where(w => w.UserId == userId && chunk.Contains(w.CatalogueKey))
                .Select(w => new { w.Kind, w.CatalogueProvider, w.CatalogueKey }).ToListAsync(cancellationToken).ConfigureAwait(false))
                wishes.Add((wish.Kind, CatalogueId.FromStored(wish.CatalogueProvider, wish.CatalogueKey)));
        }

        var changed = new HashSet<Guid>();
        foreach (var entry in entries)
        {
            var addedAt = SnugshelfDbContext.TruncateToMicroseconds(entry.AddedAt is { } at && at <= now ? at : now);
            if (local.TryGetValue(entry, out var itemId))
            {
                if (!rows.TryGetValue(itemId, out var row))
                {
                    row = new UserItemState { UserId = userId, ItemId = itemId };
                    rows[itemId] = row;
                    db.UserItemStates.Add(row);
                }
                if (row.WatchlistAddedAt is { } stored && stored <= addedAt)
                {
                    outcome.Unchanged++;
                    continue;
                }
                row.WatchlistAddedAt = addedAt;
                if (changed.Add(itemId))
                    outcome.OnShelf++;
                continue;
            }
            if (!catalogueIds.TryGetValue(entry, out var catalogueId))
            {
                outcome.Skipped.Add(new WatchlistSkipped(entry.Title, entry.Year, entry.Kind));
                continue;
            }
            if (!wishes.Add((entry.Kind, catalogueId)))
            {
                outcome.Unchanged++;
                continue;
            }
            db.WatchlistWishes.Add(new WatchlistWish
            {
                UserId = userId,
                Kind = entry.Kind,
                CatalogueProvider = catalogueId.Provider,
                CatalogueKey = catalogueId.Key,
                Title = entry.Title.Length <= WatchlistWish.MaxTitleLength ? entry.Title : entry.Title[..WatchlistWish.MaxTitleLength],
                Year = entry.Year,
                AddedAt = addedAt,
            });
            outcome.Wishes++;
        }
        if (!dryRun)
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            if (changed.Count > 0)
                bus.Publish(new ItemStateChangedEvent(userId, [.. changed]));
        }
        return outcome;
    }

    /// <summary>
    /// Entry to visible item of its content kind (D165: show = <see cref="ContentKind.Series"/>, else <see cref="ContentKind.Movie"/>)
    /// through the identity keys of each library (<see cref="IMetadataProviderRegistry.IdentityKeys"/>), keys in provider
    /// registry order; per id the oldest item (like Discover).
    /// </summary>
    private async Task<Dictionary<WatchlistEntry, Guid>> LocalItemsAsync(
        SnugshelfDbContext db, ItemViewer viewer, IReadOnlyList<WatchlistEntry> entries, CancellationToken cancellationToken)
    {
        var titles = kinds.WithContent(ContentKind.Movie).Concat(kinds.WithContent(ContentKind.Series)).ToArray();
        var libraries = await db.Libraries.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var librariesByKey = new Dictionary<string, List<Guid>>(StringComparer.Ordinal);
        foreach (var library in libraries)
        {
            foreach (var key in metadata.IdentityKeys(library))
            {
                if (!librariesByKey.TryGetValue(key, out var ids))
                    librariesByKey[key] = ids = [];
                ids.Add(library.Id);
            }
        }
        var keys = metadata.All.SelectMany(p => p.IdentityKeys).Distinct(StringComparer.Ordinal).Where(librariesByKey.ContainsKey).ToList();

        var byId = new Dictionary<(string Provider, string Value, ContentKind Content), Guid>();
        foreach (var provider in keys)
        {
            var libraryIds = librariesByKey[provider];
            var values = entries.SelectMany(e => e.ExternalIds).Where(i => i.Provider == provider).Select(i => i.Value).Distinct(StringComparer.Ordinal).ToList();
            foreach (var chunk in values.Chunk(Chunk))
            {
                var visible = db.VisibleItemsFor(viewer);
                var rows = await (from e in db.ExternalIds
                                  where e.Provider == provider && chunk.Contains(e.Value)
                                  join i in visible on e.ItemId equals i.Id
                                  where titles.Contains(i.Kind) && libraryIds.Contains(i.LibraryId)
                                  select new { e.Value, i.Kind, i.Id, i.CreatedAt }).ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (var row in rows.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id))
                    byId.TryAdd((provider, row.Value, kinds.Describe(row.Kind)!.ContentKind!.Value), row.Id);
            }
        }
        var result = new Dictionary<WatchlistEntry, Guid>(ReferenceEqualityComparer.Instance);
        foreach (var entry in entries)
        {
            var kind = entry.Kind == DiscoverKind.Show ? ContentKind.Series : ContentKind.Movie;
            foreach (var provider in keys)
            {
                var hit = entry.ExternalIds.Where(i => i.Provider == provider)
                    .Select(i => byId.TryGetValue((provider, i.Value, kind), out var id) ? id : (Guid?)null).FirstOrDefault(id => id is not null);
                if (hit is { } itemId)
                {
                    result[entry] = itemId;
                    break;
                }
            }
        }
        return result;
    }
}
