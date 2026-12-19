using System.Text.Json;

namespace Snugshelf.Server.Tests.Views.Catalogue;

/// <summary><c>GET /system/info</c> lists the served view format majors (VIEWS.md 7.1).</summary>
public sealed class SystemInfoViewFormatsTests(SnugshelfFactory factory) : IClassFixture<SnugshelfFactory>
{
    [Fact]
    public async Task System_info_carries_view_formats_1()
    {
        using var client = factory.CreateClient();

        using var doc = JsonDocument.Parse(await client.GetStringAsync(new Uri("/api/v1/system/info", UriKind.Relative), TestContext.Current.CancellationToken));

        Assert.Equal([1], doc.RootElement.GetProperty("viewFormats").EnumerateArray().Select(e => e.GetInt32()));
    }
}
