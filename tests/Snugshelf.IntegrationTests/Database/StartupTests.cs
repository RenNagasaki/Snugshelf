using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Cli;
using Snugshelf.Server.Database;
using Snugshelf.Server.Startup;

namespace Snugshelf.IntegrationTests.Database;

/// <summary>
/// Fertig-Kriterien T6 für beide Provider: Start auf leerer DB, zweite Instanz startet nicht, anderer Provider bricht ab,
/// <c>AutoMigrate=false</c> bricht ab, <c>db upgrade</c> migriert bei gestopptem Server, die CLI prüft das Schema (D50).
/// </summary>
public sealed class StartupTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<TestHost> StartAsync(TestDatabase db, params (string Key, string? Value)[] extra) => db.StartHostAsync(Ct, extra);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Fresh_database_is_migrated_and_recorded(DatabaseKind kind)
    {
        // Empty: the first start on a fresh install migrates and writes database.lock.
        using var db = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        await using (var host = await StartAsync(db))
            Assert.Equal(ExitCodes.Ok, host.ExitCode);

        Assert.Equal(kind.Name(), new ProviderLockFile(Path.Combine(db.Root, "config")).Read());
        await using var context = db.CreateContexts().CreateDbContext();
        Assert.Empty(await context.Database.GetPendingMigrationsAsync(Ct));
        var info = await context.DatabaseInfo.SingleAsync(Ct);
        Assert.Equal(kind.Name(), info.Provider);
        Assert.Equal(7, info.Id.Version);

        // Zweiter Start nach dem Stopp: nichts mehr zu migrieren, die Meta-Zeile bleibt eine.
        await using var again = await StartAsync(db);
        Assert.Equal(ExitCodes.Ok, again.ExitCode);
        Assert.Equal(1, await context.DatabaseInfo.CountAsync(Ct));
        Assert.DoesNotContain("Applying", again.Messages, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Second_instance_on_the_same_database_does_not_start(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var first = await StartAsync(db);
        Assert.Equal(ExitCodes.Ok, first.ExitCode);
        await using (var second = await StartAsync(db))
        {
            Assert.Equal(ExitCodes.InstanceLocked, second.ExitCode);
            Assert.Contains("D26", second.Messages, StringComparison.Ordinal);
        }

        // Nach dem Ende der ersten Instanz ist der Lock frei.
        await first.DisposeAsync();
        await using var third = await StartAsync(db);
        Assert.Equal(ExitCodes.Ok, third.ExitCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Other_provider_in_database_lock_aborts(DatabaseKind kind)
    {
        // Empty: the provider check must abort before anything is migrated.
        using var db = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var other = kind == DatabaseKind.Postgres ? DatabaseKind.Sqlite : DatabaseKind.Postgres;
        Directory.CreateDirectory(Path.Combine(db.Root, "config"));
        new ProviderLockFile(Path.Combine(db.Root, "config")).Write(other);
        await using var host = await StartAsync(db);

        Assert.Equal(ExitCodes.Config, host.ExitCode);
        Assert.Contains("db migrate", host.Messages, StringComparison.Ordinal);
        await using var context = db.CreateContexts().CreateDbContext();
        Assert.Empty(await context.Database.GetAppliedMigrationsAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_auto_migrate_start_aborts_until_db_upgrade(DatabaseKind kind)
    {
        // Empty: needs pending migrations for AutoMigrate=false and db upgrade.
        using var db = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        (string, string?) noAutoMigrate = ("Database:AutoMigrate", "false");

        await using (var host = await StartAsync(db, noAutoMigrate))
        {
            Assert.Equal(ExitCodes.SchemaMismatch, host.ExitCode);
            Assert.Contains("snugshelf db upgrade", host.Messages, StringComparison.Ordinal);
        }

        // Die übrigen DB-Befehle der CLI brechen bei abweichendem Schema ab (D50).
        var (commandCode, _, commandError) = await CliAsync(db, DatabaseStartupMode.Command);
        Assert.Equal(ExitCodes.SchemaMismatch, commandCode);
        Assert.Contains("pending migration", commandError, StringComparison.Ordinal);

        var (upgradeCode, upgradeOutput, upgradeError) = await CliAsync(db, DatabaseStartupMode.Upgrade);
        Assert.True(upgradeCode == ExitCodes.Ok, upgradeError);
        Assert.Contains("up to date", upgradeOutput, StringComparison.Ordinal);
        Assert.Equal(kind.Name(), new ProviderLockFile(Path.Combine(db.Root, "config")).Read());

        Assert.Equal(ExitCodes.Ok, (await CliAsync(db, DatabaseStartupMode.Command)).Code);
        await using var after = await StartAsync(db, noAutoMigrate, ("Setup:AdminUser", "root"), ("Setup:AdminPassword", "correct horse"));
        Assert.Equal(ExitCodes.Ok, after.ExitCode);

        // Neues Image mit AutoMigrate=false (M0-Sicherheitstest T6/T11): Nach db upgrade und Start liefert der Notzugang einen Code.
        var (resetCode, resetOutput, resetError) = await AdminCliAsync(db, "reset-password", "root");
        Assert.True(resetCode == ExitCodes.Ok, resetError);
        var code = resetOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[^1];
        Assert.Equal(AccessCodes.Length + 6, code.Length);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Admin_list_against_another_schema_state_fails(DatabaseKind kind)
    {
        // Empty: needs pending migrations so the CLI sees another schema state.
        using var db = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);

        // Leere DB = anderer Migrationsstand als das Image (D50): admin list bricht ab, ohne zu migrieren.
        var (code, _, error) = await AdminCliAsync(db, "list");
        Assert.Equal(ExitCodes.SchemaMismatch, code);
        Assert.Contains("pending migration", error, StringComparison.Ordinal);
        await using (var context = db.CreateContexts().CreateDbContext())
            Assert.Empty(await context.Database.GetAppliedMigrationsAsync(Ct));

        Assert.Equal(ExitCodes.Ok, (await CliAsync(db, DatabaseStartupMode.Upgrade)).Code);
        var (listCode, _, listError) = await AdminCliAsync(db, "list");
        Assert.True(listCode == ExitCodes.Ok, listError);
    }

    /// <summary>
    /// Zurückrollen auf ein älteres Image (D50, Testplan §1): Die DB trägt eine Migration, die dieses Image nicht kennt.
    /// Server und CLI brechen ab, ohne das Schema anzufassen.
    /// </summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Older_image_against_a_newer_schema_aborts_without_touching_it(DatabaseKind kind)
    {
        // Empty: version handling of the migration history from the first start on.
        using var db = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        await using (var first = await StartAsync(db))
            Assert.Equal(ExitCodes.Ok, first.ExitCode);
        const string newer = "99991231235959_FromANewerImage";
        await using (var context = db.CreateContexts().CreateDbContext())
        {
            var history = context.GetService<IHistoryRepository>();
            await context.Database.ExecuteSqlRawAsync(history.GetInsertScript(new HistoryRow(newer, "10.0.0")), Ct);
        }
        List<string> before;
        await using (var context = db.CreateContexts().CreateDbContext())
            before = [.. await context.Database.GetAppliedMigrationsAsync(Ct)];

        await using (var host = await StartAsync(db))
        {
            Assert.Equal(ExitCodes.SchemaMismatch, host.ExitCode);
            Assert.Contains(newer, host.Messages, StringComparison.Ordinal);
            Assert.Contains("D50", host.Messages, StringComparison.Ordinal);
        }
        await using (var host = await StartAsync(db, ("Database:AutoMigrate", "false")))
            Assert.Equal(ExitCodes.SchemaMismatch, host.ExitCode);
        foreach (var mode in new[] { DatabaseStartupMode.Upgrade, DatabaseStartupMode.Command })
        {
            var (code, _, error) = await CliAsync(db, mode);
            Assert.Equal(ExitCodes.SchemaMismatch, code);
            Assert.Contains(newer, error, StringComparison.Ordinal);
        }

        await using (var context = db.CreateContexts().CreateDbContext())
            Assert.Equal(before, await context.Database.GetAppliedMigrationsAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Db_upgrade_refuses_while_the_server_runs(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await using var server = await StartAsync(db);
        Assert.Equal(ExitCodes.Ok, server.ExitCode);

        var (code, _, error) = await CliAsync(db, DatabaseStartupMode.Upgrade);

        Assert.Equal(ExitCodes.InstanceLocked, code);
        Assert.Contains("stopped server", error, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Ready_reports_the_database(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await using var host = await StartAsync(db);
        Assert.Equal(ExitCodes.Ok, host.ExitCode);
        using var client = host.CreateClient();

        using var response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Unreachable_postgres_aborts_with_its_own_code_and_without_the_password()
    {
        using var db = await TestDatabase.CreateAsync(DatabaseKind.Sqlite, postgres, Ct);
        await using var host = await StartAsync(db,
            ("Database:Provider", "postgres"),
            ("Database:ConnectionString", "Host=127.0.0.1;Port=1;Username=x;Password=hunter2;Timeout=2"));

        Assert.Equal(ExitCodes.DatabaseUnavailable, host.ExitCode);
        Assert.Contains("127.0.0.1:1", host.Messages, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", host.Messages, StringComparison.Ordinal);
    }

    private static async Task<(int Code, string Output, string Error)> CliAsync(TestDatabase db, DatabaseStartupMode mode)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await CliDatabase.RunAsync(CliConfiguration(db), mode, takeLock: true, output, error, Ct);
        return (code, output.ToString(), error.ToString());
    }

    private static async Task<(int Code, string Output, string Error)> AdminCliAsync(TestDatabase db, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await AdminCommand.RunAsync(args, CliConfiguration(db), output, error, Ct);
        return (code, output.ToString(), error.ToString());
    }

    private static IConfiguration CliConfiguration(TestDatabase db)
    {
        var settings = db.Settings(
            ("Paths:Config", Path.Combine(db.Root, "config")),
            ("Paths:Cache", Path.Combine(db.Root, "cache")),
            ("Paths:Transcode", Path.Combine(db.Root, "transcode")));
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }
}
