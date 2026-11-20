using Microsoft.EntityFrameworkCore;
using Npgsql;
using Snugshelf.Core.Data;
using Snugshelf.Data;
using Snugshelf.Data.Backup;
using Snugshelf.Data.Postgres;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Backup;

/// <summary>
/// Spike A-2 (Roadmap M1): Der Restore leert das Schema mit einer Rolle, die nur ihre eigenen Objekte besitzt, nicht
/// das Schema <c>public</c> und nicht die DB. Objekte fremder Rollen lassen ihn vor jeder Änderung abbrechen.
/// </summary>
public sealed class PostgresRestoreRoleTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Restore_works_for_a_role_that_owns_only_its_tables()
    {
        var (admin, owner) = await RestrictedDatabaseAsync();
        var provider = new PostgresProvider(owner, TestPostgresClient.Instance);
        var contexts = new SnugshelfDbContextFactory(provider);
        Assert.Empty(await provider.PrepareSchemaAsync(Ct));
        await using (var context = contexts.CreateDbContext())
            await context.Database.MigrateAsync(Ct);

        var backup = provider.CreateBackup();
        var dump = Path.Combine(Path.GetTempPath(), $"snugshelf-a2-{Guid.NewGuid():N}.pgdump");
        try
        {
            await backup.DumpAsync(dump, Ct);
            var marker = new RestoreMarker(RestoreMarkerState.InProgress, DateTimeOffset.UtcNow, false, null, DateTimeOffset.UtcNow);
            await using (var staged = await backup.StageRestoreAsync(dump, marker, Ct))
            {
                Assert.Equal(contexts.CreateDbContext().Database.GetMigrations(), await staged.ReadAppliedMigrationsAsync(Ct));
                await staged.CommitAsync(Ct);
            }
            Assert.Equal(RestoreMarkerState.InProgress, (await backup.ReadMarkerAsync(Ct))!.State);

            // Eine Tabelle einer fremden Rolle im Schema: Abbruch in der Transaktion, nichts geändert.
            await using (var connection = new NpgsqlConnection(admin))
            {
                await connection.OpenAsync(Ct);
                await using var create = new NpgsqlCommand("CREATE TABLE foreign_owned (id int)", connection);
                await create.ExecuteNonQueryAsync(Ct);
            }
            var error = await Assert.ThrowsAsync<DatabaseBackupException>(() => backup.StageRestoreAsync(dump, marker, Ct));
            Assert.Contains("foreign_owned", error.Message, StringComparison.Ordinal);
            await using (var context = contexts.CreateDbContext())
                Assert.NotEmpty(await context.Database.GetAppliedMigrationsAsync(Ct));
        }
        finally
        {
            File.Delete(dump);
            using var connection = new NpgsqlConnection(owner);
            NpgsqlConnection.ClearPool(connection);
        }
    }

    /// <summary>Neue DB des Superusers, dazu eine Rolle mit CONNECT/CREATE auf der DB und USAGE/CREATE auf <c>public</c>.</summary>
    private async Task<(string Admin, string Owner)> RestrictedDatabaseAsync()
    {
        var admin = await postgres.CreateDatabaseAsync(Ct);
        var builder = new NpgsqlConnectionStringBuilder(admin);
        var role = $"snugshelf_a2_{Guid.NewGuid():N}"[..30];
        const string password = "a2-test-password";
        await using (var connection = new NpgsqlConnection(admin))
        {
            await connection.OpenAsync(Ct);
            foreach (var sql in new[]
            {
                $"CREATE ROLE {role} LOGIN PASSWORD '{password}'",
                $"GRANT CONNECT, CREATE ON DATABASE \"{builder.Database}\" TO {role}",
                $"GRANT USAGE, CREATE ON SCHEMA public TO {role}",
            })
            {
                await using var command = new NpgsqlCommand(sql, connection);
                await command.ExecuteNonQueryAsync(Ct);
            }
        }
        var owner = new NpgsqlConnectionStringBuilder(admin) { Username = role, Password = password }.ConnectionString;
        return (admin, owner);
    }
}
