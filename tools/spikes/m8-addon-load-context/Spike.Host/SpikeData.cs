using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.Sqlite;
using Spike.Addons.Abstractions;

namespace Spike.Host;

/// <summary>A fresh migrated SQLite database with one library and three items; the stub query runs on the real context.</summary>
internal sealed class SpikeData : IItemQuery
{
    public static readonly IReadOnlyList<string> ExpectedTitles = ["Alpha", "Bravo"];

    private readonly IDbContextFactory<SnugshelfDbContext> _contexts;
    private readonly Dictionary<Guid, ItemViewer> _viewers = [];

    private SpikeData(IDbContextFactory<SnugshelfDbContext> contexts) => _contexts = contexts;

    public Guid KnownViewer { get; } = Guid.NewGuid();

    public static async Task<SpikeData> CreateAsync(string databasePath, CancellationToken cancellationToken)
    {
        var contexts = new SnugshelfDbContextFactory(new SqliteProvider(databasePath));
        await new DatabaseMigrator(contexts, TimeProvider.System).MigrateAsync(cancellationToken);
        var data = new SpikeData(contexts);
        await data.SeedAsync(cancellationToken);
        return data;
    }

    private async Task SeedAsync(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var library = new Library { Name = "Spike", Type = LibraryTypeNames.Movies, CreatedAt = now };
        db.Libraries.Add(library);
        foreach (var (title, rating) in new[] { ("Alpha", 12), ("Bravo", 12), ("Charlie", 18) })
        {
            db.Items.Add(new Item
            {
                LibraryId = library.Id, Kind = ItemKind.Movie, Title = title, SortTitle = title, AddedAt = now, CreatedAt = now,
                UpdatedAt = now, AgeRating = rating, EffectiveAgeRating = rating,
            });
        }
        await db.SaveChangesAsync(cancellationToken);
        _viewers[KnownViewer] = new ItemViewer(KnownViewer, false, new HashSet<Guid> { library.Id }, 12, UnratedPolicy.Hide);
    }

    public async IAsyncEnumerable<ItemSummary> VisibleItemsAsync(Guid viewerId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!_viewers.TryGetValue(viewerId, out var viewer))
            yield break;
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var rows = await db.VisibleItemsFor(viewer).OrderBy(i => i.SortTitle)
            .Select(i => new { i.Id, i.Title, i.Kind }).ToListAsync(cancellationToken);
        foreach (var row in rows)
            yield return new ItemSummary(row.Id, row.Title, row.Kind.ToString());
    }

    public static void Release() => SqliteConnection.ClearAllPools();
}
