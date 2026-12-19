namespace Snugshelf.IntegrationTests.Postgres;

public class PostgresServerTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Test_server_is_a_supported_major_version_with_icu()
    {
        await using var connection = await postgres.OpenAsync(TestContext.Current.CancellationToken);

        // D25: Postgres 18 oder 19. server_version_num = Major * 10000 + Minor.
        var major = connection.PostgreSqlVersion.Major;
        Assert.InRange(major, 18, 19);

        // ICU ist Voraussetzung für die nicht-deterministischen Collations (DATABASE.md).
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM pg_collation WHERE collprovider = 'i'";
        var icuCollations = (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
        Assert.True(icuCollations > 0, $"Postgres aus '{postgres.Source}' ist ohne ICU gebaut");
    }
}
