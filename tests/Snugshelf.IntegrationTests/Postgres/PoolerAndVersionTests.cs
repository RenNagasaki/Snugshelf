using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using Npgsql;
using Snugshelf.Data.Postgres;
using Snugshelf.Server.Startup;
using Snugshelf.IntegrationTests.Database;
using Testcontainers.PostgreSql;

namespace Snugshelf.IntegrationTests.Postgres;

/// <summary>
/// Postgres in eigenen Containern (Testcontainers, braucht immer Docker, auch mit <c>SNUGSHELF_TEST_PG</c>): eine
/// nicht unterstützte Major-Version und PgBouncer davor. Spike d, D59: jeder Pooler wird abgewiesen, in allen vier
/// Konfigurationen aus dem Spike. Direkt verbunden gibt es keinen Befund (StartupTests).
/// </summary>
public sealed class PoolerAndVersionTests : IAsyncLifetime
{
    public const string PgBouncerImage = "edoburu/pgbouncer:v1.26.1-p0";
    public const string UnsupportedImage = "postgres:17-alpine";
    private const string Password = "postgres";

    private INetwork _network = null!;
    private PostgreSqlContainer _postgres = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _network = new NetworkBuilder().Build();
        await _network.CreateAsync();
        _postgres = new PostgreSqlBuilder(PostgresFixture.ContainerImage)
            .WithNetwork(_network)
            .WithNetworkAliases("pg")
            .WithPassword(Password)
            .Build();
        await _postgres.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _postgres.DisposeAsync();
        await _network.DisposeAsync();
    }

    public static TheoryData<string, string, string?> PgBouncerModes() => new()
    {
        { "transaction", "5", null },
        { "transaction", "1", null },
        { "transaction", "5", "1" },
        { "session", "5", null },
    };

    [Theory]
    [MemberData(nameof(PgBouncerModes))]
    public async Task Every_pgbouncer_mode_is_detected(string poolMode, string poolSize, string? roundRobin)
    {
        await using var bouncer = await StartPgBouncerAsync(poolMode, poolSize, roundRobin);

        var check = await new PostgresProvider(PgBouncerConnectionString(bouncer)).CheckServerAsync(Ct);

        Assert.True(check.Reachable, string.Join(Environment.NewLine, check.Errors));
        Assert.Contains(check.Errors, e => e.Contains("pooler", StringComparison.OrdinalIgnoreCase) && e.Contains("D59", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Start_behind_pgbouncer_aborts_before_the_lock()
    {
        await using var bouncer = await StartPgBouncerAsync("transaction", "5", null);
        await using var host = await StartPostgresHostAsync(PgBouncerConnectionString(bouncer));

        Assert.Equal(ExitCodes.Config, host.ExitCode);
        Assert.Contains("PgBouncer", host.Messages, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Direct_connection_to_the_same_server_is_not_a_pooler()
    {
        var check = await new PostgresProvider(_postgres.GetConnectionString()).CheckServerAsync(Ct);

        Assert.True(check.IsOk, string.Join(Environment.NewLine, check.Errors));
    }

    [Fact]
    public async Task Unsupported_major_version_aborts_and_names_the_supported_ones()
    {
        await using var old = new PostgreSqlBuilder(UnsupportedImage).Build();
        await old.StartAsync(Ct);
        await using var host = await StartPostgresHostAsync(old.GetConnectionString());

        Assert.Equal(ExitCodes.Config, host.ExitCode);
        Assert.Contains("Supported major versions: 18, 19", host.Messages, StringComparison.Ordinal);
    }

    private static Task<TestHost> StartPostgresHostAsync(string connectionString) =>
        TestHost.StartInTempAsync(
            new Dictionary<string, string?> { ["Database:Provider"] = "postgres", ["Database:ConnectionString"] = connectionString },
            Ct);

    private async Task<IContainer> StartPgBouncerAsync(string poolMode, string poolSize, string? roundRobin)
    {
        var builder = new ContainerBuilder(PgBouncerImage)
            .WithNetwork(_network)
            .WithEnvironment("DATABASE_URL", $"postgres://postgres:{Password}@pg:5432/postgres")
            .WithEnvironment("LISTEN_PORT", "6432")
            .WithEnvironment("AUTH_TYPE", "scram-sha-256")
            .WithEnvironment("POOL_MODE", poolMode)
            .WithEnvironment("DEFAULT_POOL_SIZE", poolSize)
            .WithPortBinding(6432, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(6432));
        if (roundRobin is not null)
            builder = builder.WithEnvironment("SERVER_ROUND_ROBIN", roundRobin);
        var container = builder.Build();
        await container.StartAsync(Ct);
        return container;
    }

    private static string PgBouncerConnectionString(IContainer bouncer) => new NpgsqlConnectionStringBuilder
    {
        Host = bouncer.Hostname,
        Port = bouncer.GetMappedPublicPort(6432),
        Username = "postgres",
        Password = Password,
        Database = "postgres",
    }.ConnectionString;
}
