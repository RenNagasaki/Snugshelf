using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Snugshelf.Core.Data;
using Snugshelf.Data;

namespace Snugshelf.IntegrationTests.Database;

/// <summary>
/// Seeds rows into a schema rolled back to an older migration. The model knows columns later migrations add, so
/// <c>SaveChanges</c> fails there; this writes only the model properties whose column the database has, converted the
/// way the provider stores them; a null value is left to the column default. Upgrade tests use it for every table a later migration changed.
/// </summary>
public static class OldSchemaRows
{
    public static async Task InsertAsync<T>(SnugshelfDbContext db, DatabaseKind kind, IEnumerable<T> rows, CancellationToken ct)
        where T : class
    {
        var entity = db.Model.FindEntityType(typeof(T)) ?? throw new InvalidOperationException($"{typeof(T).Name} is not in the model.");
        var table = entity.GetTableName()!;
        var store = StoreObjectIdentifier.Table(table, entity.GetSchema());
        var existing = (await ColumnsAsync(db, kind, table, ct)).ToHashSet(StringComparer.Ordinal);
        var columns = entity.GetProperties()
            .Where(p => !p.IsShadowProperty() && p.GetComputedColumnSql() is null)
            .Select(p => (Property: p, Column: p.GetColumnName(store)!))
            .Where(c => existing.Contains(c.Column))
            .ToList();
        foreach (var row in rows)
        {
            // A null goes in by leaving the column out: raw SQL parameters cannot carry an untyped null.
            var values = columns.Select(c => (c.Column, Value: Stored(c.Property, c.Property.GetGetter().GetClrValue(row))))
                .Where(c => c.Value is not null)
                .ToList();
            var sql = $"""INSERT INTO "{table}" ({string.Join(", ", values.Select(c => $"\"{c.Column}\""))}) VALUES ({string.Join(", ", values.Select((_, i) => $"{{{i}}}"))})""";
            await db.Database.ExecuteSqlRawAsync(sql, values.Select(c => c.Value!), ct);
        }
    }

    /// <summary>
    /// One row into a table the current model no longer knows (dropped by a later migration). Values are CLR values,
    /// stored the way the provider stores them: on SQLite a <see cref="Guid"/> as upper-case text, a
    /// <see cref="DateTimeOffset"/> as UTC ticks.
    /// </summary>
    public static Task InsertAsync(SnugshelfDbContext db, DatabaseKind kind, string table, IReadOnlyDictionary<string, object> values, CancellationToken ct)
    {
        var stored = values.Select(v => kind == DatabaseKind.Sqlite
            ? v.Value switch
            {
                Guid id => id.ToString().ToUpperInvariant(),
                DateTimeOffset at => at.UtcTicks,
                var other => other,
            }
            : v.Value).ToList();
        var sql = $"""INSERT INTO "{table}" ({string.Join(", ", values.Keys.Select(c => $"\"{c}\""))}) VALUES ({string.Join(", ", values.Select((_, i) => $"{{{i}}}"))})""";
        return db.Database.ExecuteSqlRawAsync(sql, stored, ct);
    }

    private static object? Stored(IProperty property, object? value) =>
        value is not null && property.GetTypeMapping().Converter is { } converter ? converter.ConvertToProvider(value) : value;

    public static Task<List<string>> ColumnsAsync(SnugshelfDbContext db, DatabaseKind kind, string table, CancellationToken ct) =>
        (kind == DatabaseKind.Sqlite
            ? db.Database.SqlQueryRaw<string>("""SELECT "name" AS "Value" FROM pragma_table_info({0}) ORDER BY "name" """, table)
            : db.Database.SqlQueryRaw<string>(
                """SELECT column_name::text AS "Value" FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = {0} ORDER BY column_name""", table))
        .ToListAsync(ct);
}
