using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Snugshelf.ArchitectureTests.Violations;

// Gegenprobe: Dieser Code verstößt absichtlich gegen die Architekturregeln. Die Tests in
// GuardSelfTests prüfen, dass die Regeln ihn finden. Er wird nie aufgerufen.

public static class DeliberateRawSql
{
    public static Task<int> ViaEfCore(DbContext context) =>
        context.Database.ExecuteSqlRawAsync("DELETE FROM \"Users\"");

    public static IQueryable<T> ViaFromSql<T>(DbSet<T> set)
        where T : class => set.FromSqlRaw("SELECT * FROM \"Users\"");

#pragma warning disable CA2100 // Absichtlich: Raw SQL ist der Zweck dieser Gegenprobe.
    public static void ViaCommand(NpgsqlConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        command.ExecuteNonQuery();
    }
#pragma warning restore CA2100
}

public static class DeliberateProviderDependency
{
    public static string Describe(NpgsqlConnection connection) => connection.ConnectionString;
}

public static class DeliberateItemQuery
{
    public static IQueryable<Snugshelf.Core.Entities.Item> AllItems(Snugshelf.Data.SnugshelfDbContext db) => db.Items;
}
