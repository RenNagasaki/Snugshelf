using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Server.Addons.FirstParty;
using Snugshelf.Tests.Shared.FirstParty;

namespace Snugshelf.Server.Tests.Addons.FirstParty;

/// <summary>The bundle of the test hosts (<see cref="TestFirstPartyBundle"/>), alone and in <see cref="SnugshelfFactory"/>.</summary>
public sealed class TestFirstPartyBundleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Parallel_first_reads_get_one_package_folder()
    {
        var bundle = new TestFirstPartyBundle([AddonFixturePaths.FirstParty]);

        var reads = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => bundle.ReadAsync(Ct), Ct)));

        Assert.All(reads, r => Assert.Same(reads[0], r));
        var package = Assert.Single(reads[0].Packages);
        Assert.Equal(("snugshelf.fixture.snugaddon", "snugshelf.fixture", "1.0.0"), (package.FileName, package.AddonId, package.Version));
        Assert.Equal(["first-party-key.pub", "snugshelf.fixture.snugaddon"],
            Directory.EnumerateFiles(Path.GetDirectoryName(package.Path)!).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task An_addon_the_server_would_skip_fails_the_read_with_the_reason()
    {
        using var folder = new BundleFolder();
        var addon = Path.Combine(folder.Root, "addon");
        Directory.CreateDirectory(addon);
        await File.WriteAllTextAsync(Path.Combine(addon, "addon.json"), """{ "id": "snugshelf.broken", "version": "one" }""", Ct);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => new TestFirstPartyBundle([addon]).ReadAsync(Ct));

        Assert.Equal("The test bundle holds 0 of 1 addons: snugshelf.broken.snugaddon: addon.json has no valid semantic version.", failure.Message);
    }

    [Fact]
    public async Task The_factory_starts_with_the_default_bundle()
    {
        await using var factory = new SnugshelfFactory();

        Assert.Same(TestFirstPartyBundle.Default, factory.Services.GetRequiredService<IFirstPartyBundle>());
    }

    [Fact]
    public async Task The_factory_loads_a_listed_addon()
    {
        await using var factory = new PublicAccessFactory(services: s => s.UseFirstPartyBundle(new TestFirstPartyBundle([AddonFixturePaths.FirstParty])));

        Assert.Equal((HttpStatusCode.OK, "1.0.0"), await PingAsync(factory));
    }

    [Fact]
    public async Task The_factory_loads_no_addon_after_the_opt_out()
    {
        await using var factory = new PublicAccessFactory(services: s => s.UseFirstPartyBundle(TestFirstPartyBundle.Empty));

        Assert.Equal((HttpStatusCode.NotFound, null), await PingAsync(factory));
        Assert.Same(FirstPartyBundleContents.Empty, await factory.Services.GetRequiredService<IFirstPartyBundle>().ReadAsync(Ct));
    }

    private static async Task<(HttpStatusCode Status, string? Version)> PingAsync(SnugshelfFactory factory)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/addons/snugshelf.fixture/ping");
        request.Headers.Authorization = TestAuth.Admin(Guid.CreateVersion7());
        using var response = await client.SendAsync(request, Ct);
        if (response.StatusCode != HttpStatusCode.OK)
            return (response.StatusCode, null);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return (response.StatusCode, document.RootElement.GetProperty("version").GetString());
    }
}
