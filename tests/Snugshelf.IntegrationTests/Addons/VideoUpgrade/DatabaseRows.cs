using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.IntegrationTests.Database;

namespace Snugshelf.IntegrationTests.Addons.VideoUpgrade;

/// <summary>
/// Every row of every table of the model as the database stores it, read without the entities, so a comparison sees each
/// column of each table. Read it while no host runs on the database.
/// </summary>
internal sealed class DatabaseRows
{
    private readonly SortedDictionary<string, List<string>> _tables = new(StringComparer.Ordinal);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<DatabaseRows> ReadAsync(TestDatabase db)
    {
        var rows = new DatabaseRows();
        await using var context = db.CreateContexts().CreateDbContext();
        var tables = context.Model.GetEntityTypes().Select(e => e.GetTableName()).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        await context.Database.OpenConnectionAsync(Ct);
        foreach (var table in tables)
        {
            await using var command = context.Database.GetDbConnection().CreateCommand();
            command.CommandText = $"SELECT * FROM \"{table}\"";
            await using var reader = await command.ExecuteReaderAsync(Ct);
            var read = new List<string>();
            while (await reader.ReadAsync(Ct))
                read.Add(Row(reader));
            rows._tables[table] = read;
        }
        return rows;
    }

    /// <summary>The tables that differ from <paramref name="before"/> as <c>Table -gone +new</c>; a changed row counts as both.</summary>
    public IReadOnlyList<string> ChangesSince(DatabaseRows before) =>
    [
        .. from table in _tables
           let old = before._tables[table.Key]
           let gone = old.Except(table.Value, StringComparer.Ordinal).Count()
           let added = table.Value.Except(old, StringComparer.Ordinal).Count()
           where gone > 0 || added > 0
           select string.Create(CultureInfo.InvariantCulture, $"{table.Key} -{gone} +{added}"),
    ];

    public int Count(string table) => _tables[table].Count;

    /// <summary>The tables with a row that holds <paramref name="text"/> in any column.</summary>
    public IReadOnlyList<string> TablesWith(string text) =>
        [.. from table in _tables where table.Value.Any(row => row.Contains(text, StringComparison.Ordinal)) select table.Key];

    private static string Row(DbDataReader reader) => JsonSerializer.Serialize(
        Enumerable.Range(0, reader.FieldCount).ToDictionary(reader.GetName, i => reader.IsDBNull(i) ? null : reader.GetValue(i)));
}
