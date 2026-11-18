using Microsoft.EntityFrameworkCore.Design;

namespace Snugshelf.Data.Sqlite;

/// <summary>Für <c>dotnet ef</c>: Modell und Migrationen ohne echte DB-Datei.</summary>
public sealed class SqliteDesignTimeFactory : IDesignTimeDbContextFactory<SnugshelfDbContext>
{
    public SnugshelfDbContext CreateDbContext(string[] args) =>
        new SnugshelfDbContextFactory(new SqliteProvider("snugshelf-design.db")).CreateDbContext();
}
