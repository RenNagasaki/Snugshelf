using Snugshelf.Data.Postgres;

namespace Snugshelf.Data.Postgres.Tests;

public class PostgresProviderTests
{
    [Theory]
    [InlineData(17, false)]
    [InlineData(18, true)]
    [InlineData(19, true)]
    [InlineData(20, false)]
    public void Only_the_two_supported_majors_pass(int major, bool supported)
    {
        var error = PostgresProvider.VersionError(major, $"{major}.1");

        Assert.Equal(supported, error is null);
        if (!supported)
            Assert.Contains("18, 19", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(4711, 4711, false)]
    [InlineData(4711, 4712, true)]
    public void Pooler_is_a_pid_mismatch(int startupPid, int backendPid, bool pooler) =>
        Assert.Equal(pooler, PostgresProvider.IsBehindPooler(startupPid, backendPid));

    [Fact]
    public void Description_never_contains_the_password()
    {
        var text = PostgresProvider.Describe("Host=db;Port=5433;Database=snug;Username=u;Password=s3cret");

        Assert.Equal("db:5433/snug", text);
        Assert.DoesNotContain("s3cret", PostgresProvider.Describe("Host=db;Password=s3cret;Bogus Key=1"), StringComparison.Ordinal);
    }
}
