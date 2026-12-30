using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Providers;
using Snugshelf.Server.Addons;
using Snugshelf.Tests.Shared.FirstParty;

namespace Snugshelf.IntegrationTests.Addons.Loading;

/// <summary>
/// The reserved providers (<see cref="ReservedProviders"/>) on hosts whose bundle has no provider, so nothing but the table
/// guards the ids: other addons are refused while the owner is not shipped or disabled, the owner itself loads, and a
/// reserved id is a known key owner. Throwaway addons stand in for both owners.
/// </summary>
public sealed class ReservedProviderTests(PostgresFixture postgres)
{
    private const string ContribId = LoaderContributionTests.AddonId;

    private const string Labels = """
        {
          "metadataProviders.tmdb": "T", "metadataProviders.nfo": "N", "metadataProviders.imdb": "I", "metadataProviders.tvdb": "V",
          "metadataProviders.second": "S", "metadataProviders.third": "D", "metadataProviders.tmdb.aired": "Aired",
          "catalogueProviders.tmdb": "T", "catalogueProviders.nfo": "N", "catalogueProviders.imdb": "I", "catalogueProviders.tvdb": "V"
        }
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonObject Contributes(ProviderCaseSpec spec) => new()
    {
        ["metadataProviders"] = new JsonArray([.. (spec.Metadata ?? []).Select(m => (JsonNode)m.Id)]),
        ["catalogueProviders"] = new JsonArray([.. (spec.Catalogue ?? []).Select(c => (JsonNode)c.Id)]),
    };

    /// <summary>The third-party addon with <paramref name="spec"/> next to the Library fixture; no first-party addon in the image.</summary>
    private async Task<ItemHost> StartThirdPartyAsync(DatabaseKind kind, ProviderCaseSpec spec)
    {
        var (db, addon) = await LoaderContributionTests.InstallCaseAsync(postgres, kind, typeof(ProviderCaseAddon), Contributes(spec),
            new Dictionary<string, string> { ["en"] = Labels }, ">=1.4 <2");
        await File.WriteAllTextAsync(Path.Combine(AddonFixtures.Folder(db, addon), ProviderCaseSpec.FileName),
            JsonSerializer.Serialize(spec, ProviderCaseSpec.Json), Ct);
        return await AddonFixtures.StartAsync(db, s => s.UseFirstPartyBundle(TestFirstPartyBundle.Empty));
    }

    private static async Task<(AddonStatus Status, string? Reason)> StateAsync(ItemHost host, string addonId)
    {
        var state = await AddonFixtures.StateAsync(host.Db, addonId);
        return (state.Status, state.Reason);
    }

    private static IEnumerable<string> MetadataIds(ItemHost host) =>
        host.Host.Services.GetRequiredService<IMetadataProviderRegistry>().All.Select(p => p.Id);

    private const string TakenKey = "the id is an identity key of an earlier provider";

    public static TheoryData<DatabaseKind, string, bool, string> Refusals()
    {
        var data = new TheoryData<DatabaseKind, string, bool, string>();
        foreach (var kind in (DatabaseKind[])[DatabaseKind.Postgres, DatabaseKind.Sqlite])
        {
            data.Add(kind, "tmdb", false, "metadata provider 'tmdb': the id is reserved for snugshelf.tmdb.");
            data.Add(kind, "tmdb", true, "catalogue provider 'tmdb': the id is reserved for snugshelf.tmdb.");
            data.Add(kind, "nfo", false, "metadata provider 'nfo': the id is reserved for snugshelf.nfo.");
            data.Add(kind, "nfo", true, "catalogue provider 'nfo': the id is reserved for snugshelf.nfo.");
            data.Add(kind, "imdb", false, $"metadata provider 'imdb': {TakenKey}; declare it as an own identity key to take it.");
            data.Add(kind, "tvdb", false, $"metadata provider 'tvdb': {TakenKey}; declare it as an own identity key to take it.");
            data.Add(kind, "tvdb", true, $"catalogue provider 'tvdb': {TakenKey}; only the addon's metadata provider of the same id that declares it may take it.");
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task Another_addon_taking_a_reserved_name_is_refused_while_the_owner_is_not_shipped(DatabaseKind kind, string id, bool catalogue, string reason)
    {
        await using var host = await StartThirdPartyAsync(kind,
            catalogue ? new(Catalogue: [new CatalogueSpec(id)]) : new([new MetadataSpec(id, IdentityKeys: id is "tmdb" or "nfo" ? [id] : null)]));

        Assert.Equal((AddonStatus.Failed, reason), await StateAsync(host, ContribId));
        Assert.Equal(ContribId, Assert.Single(await host.NoticesAsync(AddonErrors.LoadFailed)).Scope);
        Assert.Equal(["bookdb"], MetadataIds(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Another_addon_may_take_imdb_and_tvdb_when_it_declares_them(DatabaseKind kind)
    {
        await using var host = await StartThirdPartyAsync(kind, new(
            [new MetadataSpec("imdb", IdentityKeys: ["imdb"]), new MetadataSpec("tvdb", IdentityKeys: ["tvdb"])],
            [new CatalogueSpec("imdb"), new CatalogueSpec("tvdb")]));

        Assert.Equal((AddonStatus.Loaded, null), await StateAsync(host, ContribId));
        Assert.Equal(["bookdb", "imdb", "tvdb"], MetadataIds(host));
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, "tmdb")]
    [InlineData(DatabaseKind.Sqlite, "tmdb")]
    [InlineData(DatabaseKind.Postgres, "nfo")]
    [InlineData(DatabaseKind.Sqlite, "nfo")]
    public async Task A_reserved_id_is_a_known_key_owner_without_its_addon_and_an_unknown_one_stays_refused(DatabaseKind kind, string owner)
    {
        await using var host = await StartThirdPartyAsync(kind,
            new([new MetadataSpec("second", KeyOwner: owner), new MetadataSpec("third", KeyOwner: "imdb")]));

        Assert.Equal((AddonStatus.Loaded, null), await StateAsync(host, ContribId));
        Assert.Equal(["bookdb", "second"], MetadataIds(host));
        Assert.Equal(owner, host.Host.Services.GetRequiredService<IMetadataProviders>().Find("second")!.KeyOwner);
        Assert.Equal(
            $"Addon {ContribId}: metadata provider 'third' is not registered: its key owner 'imdb' is no provider registered at this start.",
            Assert.Single(await host.NoticesAsync(AddonErrors.LoadFailed)).Message);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_owner_registers_its_id_and_another_addon_is_refused_while_it_is_loaded_and_while_it_is_disabled(DatabaseKind kind)
    {
        var taking = new ProviderCaseSpec([new MetadataSpec("tmdb")]);
        var first = await FirstPartyRulesTests.InstallAsync(postgres, kind, typeof(ProviderCaseAddon), Contributes(taking), Labels, taking);
        var spec = new ProviderCaseSpec(
            [new MetadataSpec("tmdb", IdentityKeys: ["tmdb", "imdb", "tvdb"], Orderings: [new MetadataOrdering("aired", "aired")])], [new CatalogueSpec("tmdb")]);
        var bundle = FirstPartyRulesTests.Bundle(first, ReservedProviders.TmdbAddonId, typeof(ProviderCaseAddon), Contributes(spec), Labels, Labels, spec, alone: true);

        await first.StartOnceAsync(bundle, async host =>
        {
            Assert.Equal((AddonStatus.Loaded, null), await StateAsync(host, ReservedProviders.TmdbAddonId));
            Assert.Equal((AddonStatus.Failed, "metadata provider 'tmdb' is already registered by addon snugshelf.tmdb."), await StateAsync(host, ContribId));
            Assert.Equal(["tmdb", "bookdb"], MetadataIds(host));
            return 0;
        });
        await first.ChangeStateAsync(a => a.Enabled = false, ReservedProviders.TmdbAddonId);

        await using var off = await first.StartAsync(bundle);
        Assert.Equal((AddonStatus.Disabled, null), await StateAsync(off, ReservedProviders.TmdbAddonId));
        Assert.Equal((AddonStatus.Failed, "metadata provider 'tmdb': the id is reserved for snugshelf.tmdb."), await StateAsync(off, ContribId));
        Assert.Equal(["bookdb"], MetadataIds(off));
    }

    [Fact]
    public async Task The_table_matches_what_the_providers_themselves_report()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var registry = host.Host.Services.GetRequiredService<IMetadataProviderRegistry>();
        var catalogue = host.Host.Services.GetRequiredService<ICatalogueProviders>();

        Assert.Equal(["nfo", "tmdb"], ReservedProviders.All.Select(p => p.Id).Order(StringComparer.Ordinal));
        foreach (var reserved in ReservedProviders.All)
        {
            var provider = registry.Find(reserved.Id)!;
            Assert.Equal(provider.IdentityKeys, reserved.IdentityKeys);
            Assert.Equal(provider.Orderings.Count == 0 ? null : provider.OrderingValue(provider.Orderings[0]), reserved.DefaultOrdering);
            foreach (var key in (string[])["1", "603", "999999999999", "1000000000000", "0", "012", "-5", "+5", "6 3", "tt0133093", "", "\u0665"])
                Assert.Equal((key, catalogue.Find(reserved.Id)?.IsValidKey(key) ?? false), (key, reserved.IsCatalogueKey(key)));
        }
    }

    [Fact]
    public void A_catalogue_key_of_tmdb_is_a_positive_number_and_nfo_has_none()
    {
        var tmdb = ReservedProviders.Find("tmdb")!;

        Assert.Equal((true, false, false, false, false), (tmdb.IsCatalogueKey("603"), tmdb.IsCatalogueKey("0"), tmdb.IsCatalogueKey("-1"), tmdb.IsCatalogueKey("a"), tmdb.IsCatalogueKey(null)));
        Assert.False(ReservedProviders.Find("nfo")!.IsCatalogueKey("603"));
        Assert.Null(ReservedProviders.Find("imdb"));
    }
}
