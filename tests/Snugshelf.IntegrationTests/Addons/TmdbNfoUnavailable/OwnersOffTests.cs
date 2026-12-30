using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Addons.TmdbNfoUnavailable;

/// <summary>
/// Another addon wants the provider id <c>tmdb</c> or <c>nfo</c> while the bundled owner is disabled. Next to
/// <c>ReservedProviderTests</c>, which uses a stand-in for the owner and proves the disabled case for <c>tmdb</c> only.
/// </summary>
public sealed class OwnersOffTests(PostgresFixture postgres)
{
    [Theory]
    [InlineData(DatabaseKind.Postgres, "tmdb", AddonFixtures.TmdbId)]
    [InlineData(DatabaseKind.Sqlite, "tmdb", AddonFixtures.TmdbId)]
    [InlineData(DatabaseKind.Postgres, "nfo", AddonFixtures.NfoId)]
    [InlineData(DatabaseKind.Sqlite, "nfo", AddonFixtures.NfoId)]
    public async Task Another_addon_is_refused_while_the_bundled_owner_is_disabled(DatabaseKind kind, string id, string owner)
    {
        var spec = new ProviderCaseSpec([new MetadataSpec(id)]);
        var (db, addon) = await LoaderContributionTests.InstallCaseAsync(postgres, kind, typeof(ProviderCaseAddon),
            new JsonObject { ["metadataProviders"] = new JsonArray(id) }, new Dictionary<string, string> { ["en"] = $$"""{ "metadataProviders.{{id}}": "Taken" }""" }, ">=1.4 <2");
        await File.WriteAllTextAsync(Path.Combine(AddonFixtures.Folder(db, addon), ProviderCaseSpec.FileName),
            JsonSerializer.Serialize(spec, ProviderCaseSpec.Json), TestContext.Current.CancellationToken);
        var first = await AddonFixtures.StartAsync(db);
        using (var disabled = await first.SendAsync(HttpMethod.Put, $"/addons/{owner}/enabled", new { enabled = false }))
            Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        await first.StopAsync();

        await using var host = await AddonFixtures.StartAsync(db);

        Assert.Equal(AddonStatus.Disabled, (await AddonFixtures.StateAsync(db, owner)).Status);
        var refused = await AddonFixtures.StateAsync(db, LoaderContributionTests.AddonId);
        Assert.Equal((AddonStatus.Failed, $"metadata provider '{id}': the id is reserved for {owner}."), (refused.Status, refused.Reason));
        Assert.DoesNotContain(id, host.Host.Services.GetRequiredService<IMetadataProviderRegistry>().All.Select(p => p.Id));
    }
}
