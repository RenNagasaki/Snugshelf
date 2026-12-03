using Mono.Cecil;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Findet Aufrufe, die SQL als Text an die Datenbank geben. NetArchTest prüft nur Typ-Abhängigkeiten,
/// die Methoden stecken aber in Klassen, die auch Erlaubtes enthalten (z. B. <c>Migrate()</c>),
/// deshalb liest dieser Scanner die Aufrufe direkt aus der IL.
/// </summary>
public static class RawSqlScanner
{
    private static readonly (string Type, Func<string, bool> Method)[] Forbidden =
    [
        ("Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions",
            m => m.StartsWith("ExecuteSql", StringComparison.Ordinal) || m.StartsWith("SqlQuery", StringComparison.Ordinal)),
        ("Microsoft.EntityFrameworkCore.RelationalQueryableExtensions",
            m => m.StartsWith("FromSql", StringComparison.Ordinal)),
        ("Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder", m => m == "Sql"),
        ("System.Data.Common.DbCommand", IsCommandMember),
        ("System.Data.IDbCommand", IsCommandMember),
        ("Npgsql.NpgsqlCommand", IsCommandMember),
        ("Microsoft.Data.Sqlite.SqliteCommand", IsCommandMember),
    ];

    private static bool IsCommandMember(string method) =>
        method == "set_CommandText" || method == ".ctor" || method.StartsWith("Execute", StringComparison.Ordinal);

    /// <summary>Liefert "Typ.Methode → Ziel" für jeden verbotenen Aufruf in der Assembly.</summary>
    public static IReadOnlyList<string> Scan(string assemblyPath, Func<TypeDefinition, bool>? typeFilter = null) =>
        IlCallScanner.Scan(assemblyPath, IsForbidden, typeFilter);

    private static bool IsForbidden(MethodReference target)
    {
        var declaring = target.DeclaringType.FullName;
        foreach (var (type, method) in Forbidden)
        {
            if (declaring == type && method(target.Name))
            {
                return true;
            }
        }

        // Abgeleitete Command-Typen (z. B. eigene DbCommand-Wrapper) erwischt die Basisklasse.
        return target.Name == "set_CommandText" && InheritsFrom(target.DeclaringType, "System.Data.Common.DbCommand");
    }

    private static bool InheritsFrom(TypeReference type, string baseName)
    {
        try
        {
            for (var current = type.Resolve(); current is not null; current = current.BaseType?.Resolve())
            {
                if (current.FullName == baseName)
                {
                    return true;
                }
            }
        }
        catch (AssemblyResolutionException)
        {
            // Nicht auflösbar: dann greifen nur die direkten Einträge oben.
        }

        return false;
    }
}
