using Microsoft.EntityFrameworkCore.Design;

namespace Snugshelf.Data.Postgres;

/// <summary>
/// Für <c>dotnet ef</c> (<c>tools/add-migration.sh</c>, <c>tools/check-migrations.sh</c>): Modell und Migrationen
/// entstehen ohne Verbindung, der Connection-String ist nur ein Platzhalter.
/// </summary>
public sealed class PostgresDesignTimeFactory : IDesignTimeDbContextFactory<SnugshelfDbContext>
{
    public SnugshelfDbContext CreateDbContext(string[] args) =>
        new SnugshelfDbContextFactory(new PostgresProvider("Host=localhost;Database=snugshelf_design")).CreateDbContext();
}
