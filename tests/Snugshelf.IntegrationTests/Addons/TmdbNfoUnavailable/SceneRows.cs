using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Metadata;

namespace Snugshelf.IntegrationTests.Addons.TmdbNfoUnavailable;

/// <summary>
/// Whole rows of the library, metadata and user tables of a running host, one entry per primary key. A refresh writes the
/// credits of an item anew, so a credit counts by item and position and its own id is left out. Without the media streams:
/// they come from ffprobe alone, and the job <c>stream-details</c> of every server start completes them.
/// </summary>
internal sealed class SceneRows
{
    private readonly SortedDictionary<string, JsonObject> _rows = new(StringComparer.Ordinal);

    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<SceneRows> ReadAsync(ItemHost host)
    {
        var rows = new SceneRows();
        await using var db = await host.ContextAsync();
        await rows.AddAsync(db, db.Libraries);
        await rows.AddAsync(db, db.Items);
        await rows.AddAsync(db, db.ExternalIds);
        await rows.AddAsync(db, db.ItemImages);
        await rows.AddAsync(db, db.ItemThemes);
        await rows.AddAsync(db, db.Genres);
        await rows.AddAsync(db, db.ItemGenres);
        await rows.AddAsync(db, db.Tags);
        await rows.AddAsync(db, db.ItemTags);
        await rows.AddAsync(db, db.People);
        await rows.AddAsync(db, db.Credits);
        await rows.AddAsync(db, db.Collections);
        await rows.AddAsync(db, db.ItemCollections);
        await rows.AddAsync(db, db.MediaVersions);
        await rows.AddAsync(db, db.MediaFiles);
        await rows.AddAsync(db, db.PlayEvents);
        await rows.AddAsync(db, db.UserItemStates);
        await rows.AddAsync(db, db.WatchlistWishes);
        await rows.AddAsync(db, db.MediaRequests);
        await rows.AddAsync(db, db.Recommendations);
        return rows;
    }

    public int Count<T>() => _rows.Keys.Count(k => k.StartsWith(typeof(T).Name + " ", StringComparison.Ordinal));

    /// <summary>
    /// What differs from <paramref name="before"/>: <c>Table id.Property: old -> new</c>, <c>- Table id</c> and
    /// <c>+ Table id</c>. The stamps every refresh sets on an item are left out unless <paramref name="stamps"/> is set.
    /// </summary>
    public IReadOnlyList<string> ChangesSince(SceneRows before, bool stamps = false)
    {
        var changes = before._rows.Keys.Except(_rows.Keys).Select(id => "- " + id)
            .Concat(_rows.Keys.Except(before._rows.Keys).Select(id => "+ " + id)).ToList();
        foreach (var (id, row) in _rows)
        {
            if (!before._rows.TryGetValue(id, out var old))
                continue;
            foreach (var (name, value) in row)
            {
                if ((stamps || !IsStamp(id, name)) && Text(old[name]) != Text(value))
                    changes.Add($"{id}.{name}: {Text(old[name])} -> {Text(value)}");
            }
        }
        return changes;
    }

    /// <summary>The columns of <paramref name="item"/> among <paramref name="changes"/>, and every other change as it is.</summary>
    public static IEnumerable<string> ColumnsOf(Guid item, IReadOnlyList<string> changes)
    {
        var prefix = $"{nameof(Item)} {item}.";
        return changes.Select(c => c.StartsWith(prefix, StringComparison.Ordinal) ? c[prefix.Length..].Split(':')[0] : c).Order(StringComparer.Ordinal);
    }

    /// <summary>What the changed NFO file of the Matrix sets: title and plot with the columns that follow the title.</summary>
    public static readonly IReadOnlyList<string> NfoColumns =
        [nameof(Item.SearchText), nameof(Item.SortKey), nameof(Item.SortTitle), nameof(Item.Summary), nameof(Item.Title)];

    /// <summary>Values that were set in <paramref name="before"/> and are empty now.</summary>
    public IReadOnlyList<string> EmptiedSince(SceneRows before)
    {
        var emptied = new List<string>();
        foreach (var (id, row) in _rows)
        {
            if (!before._rows.TryGetValue(id, out var old))
                continue;
            foreach (var (name, value) in row)
            {
                if (IsEmpty(value) && !IsEmpty(old[name]))
                    emptied.Add($"{id}.{name}");
            }
        }
        return emptied;
    }

    private static bool IsStamp(string id, string name) =>
        id.StartsWith(nameof(Item) + " ", StringComparison.Ordinal) && name is nameof(Item.UpdatedAt) or nameof(Item.Version);

    private static bool IsEmpty(JsonNode? value) => Text(value) is "null" or "\"\"" or "[]" or "{}" or "\"{}\"" or "\"[]\"";

    private static string Text(JsonNode? value) => value?.ToJsonString(Plain) ?? "null";

    private async Task AddAsync<T>(SnugshelfDbContext db, IQueryable<T> table)
        where T : class
    {
        List<string> columns = typeof(T) == typeof(Credit)
            ? [nameof(Credit.ItemId), nameof(Credit.Order)]
            : [.. db.Model.FindEntityType(typeof(T))!.FindPrimaryKey()!.Properties.Select(p => p.Name)];
        foreach (var entity in await table.AsNoTracking().ToListAsync(Ct))
        {
            var row = JsonSerializer.SerializeToNode(entity)!.AsObject();
            if (entity is Credit)
                row.Remove(nameof(Credit.Id));
            _rows.Add($"{typeof(T).Name} {string.Join('/', columns.Select(c => row[c]!.ToString()))}", row);
        }
    }
}
