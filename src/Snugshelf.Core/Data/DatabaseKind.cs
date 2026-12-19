namespace Snugshelf.Core.Data;

/// <summary>Die beiden unterstützten Datenbanken (DATABASE.md). Nur die Provider und der Start kennen den Wert.</summary>
public enum DatabaseKind
{
    Postgres,
    Sqlite,
}

/// <summary>Namen der Provider in <c>Database:Provider</c>, <c>/config/database.lock</c> und der Meta-Tabelle.</summary>
public static class DatabaseKinds
{
    public const string PostgresName = "postgres";
    public const string SqliteName = "sqlite";

    public static string Name(this DatabaseKind kind) => kind switch
    {
        DatabaseKind.Postgres => PostgresName,
        DatabaseKind.Sqlite => SqliteName,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static bool TryParse(string? name, out DatabaseKind kind)
    {
        switch (name?.Trim().ToLowerInvariant())
        {
            case PostgresName:
                kind = DatabaseKind.Postgres;
                return true;
            case SqliteName:
                kind = DatabaseKind.Sqlite;
                return true;
            default:
                kind = default;
                return false;
        }
    }
}
