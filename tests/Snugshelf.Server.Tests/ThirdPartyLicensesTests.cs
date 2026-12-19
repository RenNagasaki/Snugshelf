using System.Net.Http.Json;
using Snugshelf.Server.Api;

namespace Snugshelf.Server.Tests;

/// <summary><c>GET /system/licenses</c> (AGPL §13, „Über“-Seite): liest die Dateien aus <c>tools/check-licenses.sh</c>.</summary>
public sealed class ThirdPartyLicensesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "snugshelf-licenses", Guid.NewGuid().ToString("N"));

    public ThirdPartyLicensesTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Without_files_there_are_no_notices_and_no_programs()
    {
        var result = new ThirdPartyLicenses(_dir).Get();

        Assert.Null(result.Notices);
        Assert.Empty(result.Programs);
    }

    [Fact]
    public void Reads_notices_and_programs_written_by_the_license_check()
    {
        File.WriteAllText(Path.Combine(_dir, ThirdPartyLicenses.NoticesFile), "# Third-party notices\n");
        File.WriteAllText(Path.Combine(_dir, ThirdPartyLicenses.ProgramsFile),
            """[{"name":"jellyfin-ffmpeg","version":"8.1.3-2-noble","license":"GPL-3.0-or-later","sourceUrl":"https://github.com/jellyfin/jellyfin-ffmpeg/tree/v8.1.3-2"}]""");

        var result = new ThirdPartyLicenses(_dir).Get();

        Assert.Equal("# Third-party notices\n", result.Notices);
        var ffmpeg = Assert.Single(result.Programs);
        Assert.Equal("jellyfin-ffmpeg", ffmpeg.Name);
        Assert.EndsWith("/tree/v8.1.3-2", ffmpeg.SourceUrl, StringComparison.Ordinal);
    }
}

public sealed class ThirdPartyLicensesEndpointTests(SnugshelfFactory factory) : IClassFixture<SnugshelfFactory>
{
    [Fact]
    public async Task Licenses_are_readable_without_sign_in()
    {
        using var client = factory.CreateClient();

        var result = await client.GetFromJsonAsync<ThirdPartyLicensesResponse>("/api/v1/system/licenses", TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.NotNull(result.Programs);
    }
}
