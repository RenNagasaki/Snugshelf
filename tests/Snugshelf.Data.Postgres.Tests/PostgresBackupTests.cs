using Snugshelf.Data.Backup;
using Snugshelf.Data.Postgres.Backup;

namespace Snugshelf.Data.Postgres.Tests;

/// <summary>Auswahl des Clients je Server-Major und libpq-Umgebung (DATABASE.md „Backup und Restore“).</summary>
public class PostgresBackupTests
{
    [Theory]
    [InlineData("180001", 18)]
    [InlineData("190000", 19)]
    [InlineData("170005", 17)]
    public void Major_comes_from_server_version_num(string versionNum, int major) =>
        Assert.Equal(major, PostgresBackup.MajorFromVersionNum(versionNum));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("18.1")]
    [InlineData("90624")]
    public void Unexpected_version_num_is_an_error(string? versionNum) =>
        Assert.Throws<DatabaseBackupException>(() => PostgresBackup.MajorFromVersionNum(versionNum));

    [Fact]
    public void Client_is_taken_from_the_major_of_the_server_not_from_pg_wrapper() =>
        Assert.Equal("/usr/lib/postgresql/19/bin/pg_restore", LocalPostgresClient.ToolPath(LocalPostgresClient.DefaultRoot, 19, "pg_restore"));

    [Fact]
    public async Task Missing_client_names_the_major()
    {
        var client = new LocalPostgresClient(Path.Combine(Path.GetTempPath(), "no-postgres-" + Guid.NewGuid().ToString("N")));
        var error = await Assert.ThrowsAsync<DatabaseBackupException>(() => client.RunAsync(
            new PostgresToolCall(19, "pg_dump", [], new Dictionary<string, string>()), TestContext.Current.CancellationToken));
        Assert.Contains("postgresql-client-19", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Connection_data_goes_into_the_environment()
    {
        var environment = PostgresClientEnvironment.From("Host=db;Port=5433;Database=snug;Username=app;Password=s3cret;SSL Mode=Require", "snugshelf-backup");

        Assert.Equal("db", environment["PGHOST"]);
        Assert.Equal("5433", environment["PGPORT"]);
        Assert.Equal("snug", environment["PGDATABASE"]);
        Assert.Equal("app", environment["PGUSER"]);
        Assert.Equal("s3cret", environment["PGPASSWORD"]);
        Assert.Equal("require", environment["PGSSLMODE"]);
        Assert.Equal("snugshelf-backup", environment["PGAPPNAME"]);
    }
}
