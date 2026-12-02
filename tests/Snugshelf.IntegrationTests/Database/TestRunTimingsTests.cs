using System.Globalization;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Startup;

namespace Snugshelf.IntegrationTests.Database;

/// <summary>Runs alone: the live host counter is process-wide, parallel tests would move it between two reads.</summary>
[CollectionDefinition(DisableParallelization = true)]
public sealed class TestRunTimingsCollection;

[Collection(typeof(TestRunTimingsCollection))]
public sealed class TestRunTimingsTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string CurrentTest => TestContext.Current.Test!.TestDisplayName;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Host_start_and_stop_and_database_creation_are_recorded(DatabaseKind kind)
    {
        // Template first, so its template-create record is not among this test's records.
        await postgres.Templates.GetAsync(kind, Ct);
        var directory = NewTempDirectory();
        var previous = TestRunTimings.Redirect(directory);
        try
        {
            using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
            var before = TestRunTimings.LiveHosts;
            await using (var host = await db.StartHostAsync(Ct))
                Assert.Equal(ExitCodes.Ok, host.ExitCode);

            var lines = File.ReadAllLines(TestRunTimings.FilePath(directory));
            Assert.Equal(TestRunTimings.Header, lines[0]);
            var own = OwnRecords(lines);
            Assert.Equal(["db-create", "host-start", "host-stop"], own.Select(r => r["event"]));
            Assert.Equal(kind.Name(), own[0]["kind"]);
            Assert.InRange(Ms(own[0]["ms"]), 0L, long.MaxValue);

            var start = own.Single(r => r["event"] == "host-start");
            Assert.Equal(kind.Name(), start["kind"]);
            Assert.Equal(before + 1, int.Parse(start["live_hosts"], CultureInfo.InvariantCulture));
            var total = Ms(start["ms"]);
            var phases = Ms(start["build_ms"]) + Ms(start["startup_ms"]) + Ms(start["start_ms"]);
            Assert.InRange(phases, 0, total);

            var stop = own.Single(r => r["event"] == "host-stop");
            Assert.Equal(kind.Name(), stop["kind"]);
            Assert.Equal(before, int.Parse(stop["live_hosts"], CultureInfo.InvariantCulture));
            Assert.InRange(Ms(stop["ms"]), 0L, long.MaxValue);
            Assert.Equal("", stop["build_ms"]);
        }
        finally
        {
            TestRunTimings.Redirect(previous);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Failed_start_steps_leave_start_ms_empty_and_still_count_the_built_host()
    {
        var directory = NewTempDirectory();
        var previous = TestRunTimings.Redirect(directory);
        try
        {
            // Empty: AutoMigrate=false fails the start steps only with pending migrations.
            using var db = await TestDatabase.CreateEmptyAsync(DatabaseKind.Sqlite, postgres, Ct);
            var before = TestRunTimings.LiveHosts;
            await using (var host = await db.StartHostAsync(Ct, ("Database:AutoMigrate", "false")))
                Assert.Equal(ExitCodes.SchemaMismatch, host.ExitCode);

            var own = OwnRecords(File.ReadAllLines(TestRunTimings.FilePath(directory)));
            Assert.Equal(["db-create", "host-start", "host-stop"], own.Select(r => r["event"]));
            Assert.Equal("sqlite", own[0]["kind"]);
            var start = own[1];
            Assert.Equal(before + 1, int.Parse(start["live_hosts"], CultureInfo.InvariantCulture));
            Assert.InRange(Ms(start["build_ms"]) + Ms(start["startup_ms"]), 0, Ms(start["ms"]));
            Assert.Equal("", start["start_ms"]);
            Assert.Equal(before, int.Parse(own[2]["live_hosts"], CultureInfo.InvariantCulture));
        }
        finally
        {
            TestRunTimings.Redirect(previous);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Nothing_is_written_when_the_directory_is_unset(string? setting)
    {
        var previous = TestRunTimings.Redirect(setting);
        try
        {
            var previousFile = previous is null ? null : TestRunTimings.FilePath(previous);
            var previousLength = previousFile is not null && File.Exists(previousFile) ? new FileInfo(previousFile).Length : -1;
            var before = TestRunTimings.LiveHosts;
            using var db = await TestDatabase.CreateAsync(DatabaseKind.Postgres, postgres, Ct);
            await using (var host = await db.StartHostAsync(Ct))
                Assert.Equal(before + 1, TestRunTimings.LiveHosts);

            Assert.Null(TestRunTimings.Directory);
            Assert.Equal(before, TestRunTimings.LiveHosts);
            if (previousFile is not null)
                Assert.Equal(previousLength, File.Exists(previousFile) ? new FileInfo(previousFile).Length : -1);
        }
        finally
        {
            TestRunTimings.Redirect(previous);
        }
    }

    internal static string NewTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "snugshelf-it-timings", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    internal static List<Dictionary<string, string>> OwnRecords(string[] lines)
    {
        var columns = lines[0].Split('\t');
        var records = new List<Dictionary<string, string>>();
        foreach (var line in lines.Skip(1))
        {
            var fields = line.Split('\t');
            Assert.Equal(columns.Length, fields.Length);
            var record = columns.Zip(fields).ToDictionary(p => p.First, p => p.Second);
            if (record["test"] == CurrentTest)
                records.Add(record);
        }
        return records;
    }

    /// <summary>NumberStyles.None rejects a sign, so a negative or empty value fails the parse.</summary>
    private static long Ms(string field) => long.Parse(field, NumberStyles.None, CultureInfo.InvariantCulture);
}
