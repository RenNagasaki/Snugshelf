using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Events;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Core.Catalogue.Providers;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Providers;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The provider checks of start step 8a (contract 1.4.0, D169): the Library fixture (<c>bookdb</c> as metadata and
/// catalogue provider, identity key <c>bookdb</c>) loads after the bundled <c>nfo</c> and <c>tmdb</c>
/// (identity keys <c>tmdb</c>, <c>imdb</c>); <see cref="ProviderCaseAddon"/> is the later addon. Both providers.
/// </summary>
public sealed class ProviderLoaderTests(PostgresFixture postgres)
{
    private const string Labels = """
        {
          "libraryTypes.comics": "Comics",
          "metadataProviders.comicdb": "ComicDB",
          "metadataProviders.comicdb.by-issue": "By issue",
          "metadataProviders.imdb": "IMDb",
          "metadataProviders.second": "Second",
          "catalogueProviders.comicdb": "ComicDB",
          "catalogueProviders.comicdb.credit": "Data by ComicDB",
          "catalogueProviders.imdb": "IMDb",
          "catalogueLists.comicdb.fresh": "Fresh",
          "catalogueGroups.comicdb.comics": "Comics"
        }
        """;

    private static CatalogueList Fresh(string key = "fresh", string contentKind = CatalogueContentKinds.Series, string[]? places = null,
        string? group = null, CatalogueLibraryFilter? filter = null, string labelKey = "fresh") =>
        new(key, labelKey, contentKind, places ?? [CataloguePlaces.Discover], group, filter);

    private sealed record Case(ProviderCaseSpec Spec, string Reason, string Labels = Labels, JsonObject? Contributes = null);

    private static readonly IReadOnlyDictionary<string, Case> Cases = new Dictionary<string, Case>
    {
        ["metadata id of a first-party provider"] = new(new([new MetadataSpec("tmdb")]), "metadata provider 'tmdb' is already registered by addon snugshelf.tmdb."),
        ["catalogue id of a first-party metadata provider"] = new(new(Catalogue: [new CatalogueSpec("nfo")]),
            "catalogue provider 'nfo' is already registered by addon snugshelf.nfo."),
        ["catalogue id of an earlier addon"] = new(new(Catalogue: [new CatalogueSpec("bookdb")]),
            "catalogue provider 'bookdb' is already registered by addon org.example.books."),
        ["metadata id of an earlier addon's catalogue provider"] = new(new([new MetadataSpec("bookdb")]),
            "metadata provider 'bookdb' is already registered by addon org.example.books."),
        ["reserved id"] = new(new([new MetadataSpec("file")]), "metadata provider 'file': the id is reserved for the file numbering."),
        ["id off pattern"] = new(new([new MetadataSpec("ComicDB")]), "metadata provider 'ComicDB': the id does not match"),
        ["id too long"] = new(new([new MetadataSpec("c" + new string('d', 32))]), "the id does not match"),
        ["same id twice"] = new(new([new MetadataSpec("comicdb"), new MetadataSpec("comicdb")]), "metadata provider 'comicdb' is registered twice."),
        ["not listed"] = new(new([new MetadataSpec("comicdb")]), "'comicdb' is registered but not listed in contributes.metadataProviders.",
            Contributes: new JsonObject()),
        ["no kind"] = new(new([new MetadataSpec("comicdb", Kinds: [])]), "metadata provider 'comicdb' serves no kind."),
        ["kind off pattern"] = new(new([new MetadataSpec("comicdb", Kinds: ["movie", "Comic"])]),
            "metadata provider 'comicdb' serves the kind 'Comic', which is no valid kind name"),
        ["kind twice"] = new(new([new MetadataSpec("comicdb", Kinds: ["movie", "movie"])]), "kind of metadata provider 'comicdb' 'movie' is registered twice."),
        ["identity key off pattern"] = new(new([new MetadataSpec("comicdb", IdentityKeys: ["Comic"])]),
            "metadata provider 'comicdb': the identity key 'Comic' does not match"),
        ["id is an earlier identity key"] = new(new([new MetadataSpec("imdb")]),
            "metadata provider 'imdb': the id is an identity key of an earlier provider; declare it as an own identity key to take it."),
        ["catalogue id is an earlier identity key"] = new(new(Catalogue: [new CatalogueSpec("imdb")]),
            "catalogue provider 'imdb': the id is an identity key of an earlier provider"),
        ["ordering with a dot"] = new(new([new MetadataSpec("comicdb", Orderings: [new MetadataOrdering("by.issue", "by-issue")])]),
            "metadata provider 'comicdb': the ordering 'by.issue' does not match"),
        ["ordering without English label"] = new(new([new MetadataSpec("comicdb", Orderings: [new MetadataOrdering("issue", "issue")])]),
            "ordering 'issue' of metadata provider 'comicdb' has no English label ('metadataProviders.comicdb.issue' in translations/en.json)."),
        ["metadata provider without English label"] = new(new([new MetadataSpec("second")]),
            "metadata provider 'second' has no English label", """{ "metadataProviders.comicdb": "ComicDB" }"""),
        ["images without size"] = new(new([new MetadataSpec("comicdb", ImageSizes: [])]), "metadata provider 'comicdb': its images name no size."),
        ["image size off pattern"] = new(new(Catalogue: [new CatalogueSpec("comicdb", ImageSizes: ["w.185"])]),
            "catalogue provider 'comicdb': the image size 'w.185' does not match"),
        ["metadata photo size outside the sizes"] = new(new([new MetadataSpec("comicdb", ImageSizes: ["small"], PhotoSize: "large")]),
            "metadata provider 'comicdb': the photo size 'large' is none of its image sizes."),
        ["catalogue photo size outside the sizes"] = new(new(Catalogue: [new CatalogueSpec("comicdb", ImageSizes: ["small"], PhotoSize: "large")]),
            "catalogue provider 'comicdb': the photo size 'large' is none of its image sizes."),
        ["provider throws while read"] = new(new([new MetadataSpec("comicdb", Throws: true)]),
            "metadata provider 'comicdb': the kinds are not ready."),
        ["list content kind unknown"] = new(new(Catalogue: [new CatalogueSpec("comicdb", [Fresh(contentKind: "comic")])]),
            "list 'fresh' of catalogue provider 'comicdb': the content kind 'comic' is neither 'movie' nor 'series'."),
        ["list without place"] = new(new(Catalogue: [new CatalogueSpec("comicdb", [Fresh(places: [])])]),
            "list 'fresh' of catalogue provider 'comicdb' names no place."),
        ["list with unknown place"] = new(new(Catalogue: [new CatalogueSpec("comicdb", [Fresh(places: ["home"])])]),
            "list 'fresh' of catalogue provider 'comicdb': the place 'home' is neither 'discover' nor 'library'."),
        ["list key twice"] = new(new(Catalogue: [new CatalogueSpec("comicdb", [Fresh(), Fresh()])]),
            "list of catalogue provider 'comicdb' 'fresh' is registered twice."),
        ["list key off pattern"] = new(new(Catalogue: [new CatalogueSpec("comicdb", [Fresh(key: "Fresh")])]),
            "list 'Fresh' of catalogue provider 'comicdb': the key does not match"),
        ["list without English label"] = new(new(Catalogue: [new CatalogueSpec("comicdb", [Fresh(key: "stale", labelKey: "stale")])]),
            "list 'stale' of catalogue provider 'comicdb' has no English label ('catalogueLists.comicdb.stale' in translations/en.json)."),
        ["group without English label"] = new(new(Catalogue: [new CatalogueSpec("comicdb", [Fresh(group: "manga")])]),
            "group 'manga' of catalogue provider 'comicdb' has no English label ('catalogueGroups.comicdb.manga' in translations/en.json)."),
        ["library filter key off pattern"] = new(new(Catalogue: [new CatalogueSpec("comicdb", [Fresh(filter: new CatalogueLibraryFilter("is-anime", true))])]),
            "list 'fresh' of catalogue provider 'comicdb': the library filter key 'is-anime' does not match"),
        ["attribution without English label"] = new(new(Catalogue: [new CatalogueSpec("comicdb", Attribution: "thanks")]),
            "attribution of catalogue provider 'comicdb' has no English label ('catalogueProviders.comicdb.thanks' in translations/en.json)."),
        ["catalogue provider without English label"] = new(new(Catalogue: [new CatalogueSpec("comicdb")]),
            "catalogue provider 'comicdb' has no English label", """{ "metadataProviders.comicdb": "ComicDB" }"""),
    };

    public static TheoryData<DatabaseKind, string> CaseNames()
    {
        var data = new TheoryData<DatabaseKind, string>();
        foreach (var kind in (DatabaseKind[])[DatabaseKind.Postgres, DatabaseKind.Sqlite])
        {
            foreach (var name in Cases.Keys)
                data.Add(kind, name);
        }
        return data;
    }

    private static JsonObject ContributesOf(ProviderCaseSpec spec)
    {
        var contributes = new JsonObject
        {
            ["metadataProviders"] = new JsonArray([.. (spec.Metadata ?? []).Select(m => (JsonNode)m.Id).Distinct()]),
            ["catalogueProviders"] = new JsonArray([.. (spec.Catalogue ?? []).Select(c => (JsonNode)c.Id).Distinct()]),
        };
        if (spec.Comics)
        {
            contributes["libraryTypes"] = new JsonArray("comics");
            contributes["engines"] = new JsonArray("page-reader");
        }
        return contributes;
    }

    private async Task<(TestDatabase Db, AddonFixture Addon)> InstallAsync(DatabaseKind kind, ProviderCaseSpec spec, string labels,
        JsonObject? contributes = null)
    {
        var (db, addon) = await LoaderContributionTests.InstallCaseAsync(postgres, kind, typeof(ProviderCaseAddon), contributes ?? ContributesOf(spec),
            new Dictionary<string, string> { ["en"] = labels }, ">=1.4 <2");
        await File.WriteAllTextAsync(Path.Combine(AddonFixtures.Folder(db, addon), ProviderCaseSpec.FileName),
            JsonSerializer.Serialize(spec, ProviderCaseSpec.Json), TestContext.Current.CancellationToken);
        return (db, addon);
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public async Task A_refused_provider_fails_only_that_addon(DatabaseKind kind, string name)
    {
        var @case = Cases[name];
        var (db, addon) = await InstallAsync(kind, @case.Spec, @case.Labels, @case.Contributes);

        await using var host = await AddonFixtures.StartAsync(db);

        await LoaderTests.AssertFailedAsync(host, addon, @case.Reason, AddonFixture.Library);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_kind_no_library_type_provides_loads_with_a_warning_and_the_provider_is_inert_for_it(DatabaseKind kind)
    {
        var spec = new ProviderCaseSpec([new MetadataSpec("comicdb", ["comic", "movie"]), new MetadataSpec("second", ["comic"])]);
        var (db, _) = await InstallAsync(kind, spec, Labels);

        await using var host = await AddonFixtures.StartAsync(db);

        Assert.Equal(AddonStatus.Loaded, (await AddonFixtures.StateAsync(db, LoaderContributionTests.AddonId)).Status);
        Assert.Empty(await host.NoticesAsync(AddonErrors.LoadFailed));
        Assert.Equal([(LoaderContributionTests.AddonId, "comicdb", "comic"), (LoaderContributionTests.AddonId, "second", "comic")], AbsentKinds(host));
        var listed = JsonNode.Parse(await (await host.SendAsync(HttpMethod.Get, "/metadata-providers")).Content
            .ReadAsStringAsync(TestContext.Current.CancellationToken))!["providers"]!.AsArray();
        Assert.Equal([("comicdb", "movie"), ("second", "")], listed.TakeLast(2)
            .Select(p => ((string)p!["id"]!, string.Join(',', p["kinds"]!.AsArray().Select(k => (string)k!)))));

        var created = await host.CreateLibraryAsync("Films", ItemHost.Movies, host.Folder("films"), new { metadataProviders = new[] { "comicdb" } });
        Assert.Equal("[\"comicdb\"]", created.Settings["MetadataProviders"]!.ToJsonString());
        var refused = await host.SendAsync(HttpMethod.Post, "/libraries",
            new { name = "Other", type = ItemHost.Movies, folders = new[] { host.Folder("other") }, settings = new { metadataProviders = new[] { "second" } } });
        Assert.Equal((HttpStatusCode.BadRequest, "library.settings_invalid"), (refused.StatusCode, await ItemHost.CodeAsync(refused)));
    }

    /// <summary>Addon id, provider and kind of every start warning about a kind no library type provides.</summary>
    internal static IReadOnlyList<(string Addon, string Provider, string Kind)> AbsentKinds(ItemHost host) =>
        [.. host.Host.Logs.Events
            .Where(e => e.Level == LogEventLevel.Warning && e.MessageTemplate.Text.Contains("which no library type provides at this start", StringComparison.Ordinal))
            .Select(e => (Text(e, "AddonId"), Text(e, "ProviderId"), Text(e, "Kind")))];

    private static string Text(LogEvent e, string property) => (string)((ScalarValue)e.Properties[property]).Value!;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unknown_key_owner_refuses_that_provider_and_one_naming_it_at_the_freeze_and_the_addon_stays_loaded(DatabaseKind kind)
    {
        var spec = new ProviderCaseSpec([new MetadataSpec("comicdb", KeyOwner: "nobody"), new MetadataSpec("second", KeyOwner: "comicdb")]);
        var (db, _) = await InstallAsync(kind, spec, Labels);

        await using var host = await AddonFixtures.StartAsync(db);

        Assert.Equal(AddonStatus.Loaded, (await AddonFixtures.StateAsync(db, LoaderContributionTests.AddonId)).Status);
        Assert.Equal(["nfo", "tmdb", "bookdb"], host.Host.Services.GetRequiredService<IMetadataProviderRegistry>().All.Select(p => p.Id));
        Assert.Null(host.Host.Services.GetRequiredService<IMetadataProviders>().Find("comicdb"));
        var notice = Assert.Single(await host.NoticesAsync(AddonErrors.LoadFailed));
        Assert.Equal(
            (LoaderContributionTests.AddonId, $"Addon {LoaderContributionTests.AddonId}: "
                + "metadata provider 'comicdb' is not registered: its key owner 'nobody' is no provider registered at this start. "
                + "metadata provider 'second' is not registered: its key owner 'comicdb' is no provider registered at this start."),
            (notice.Scope, notice.Message));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_key_owner_may_name_a_built_in_or_a_later_addon(DatabaseKind kind)
    {
        var spec = new ProviderCaseSpec([new MetadataSpec("comicdb", KeyOwner: "tmdb"), new MetadataSpec("second", KeyOwner: "fullmeta")]);
        var (db, _) = await InstallAsync(kind, spec, Labels);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);

        await using var host = await AddonFixtures.StartAsync(db);

        Assert.Equal(
            ["nfo", "tmdb", "bookdb", "comicdb", "second", "fullmeta", "fullfiles"],
            host.Host.Services.GetRequiredService<IMetadataProviderRegistry>().All.Select(p => p.Id));
        var providers = host.Host.Services.GetRequiredService<IMetadataProviders>();
        Assert.Equal(("tmdb", "fullmeta", "fullmeta", "tmdb"),
            (providers.Find("comicdb")!.KeyOwner, providers.Find("second")!.KeyOwner, providers.Find("fullfiles")!.KeyOwner, providers.Find("nfo")!.KeyOwner));
        Assert.Equal((false, true, true), (providers.Find("comicdb")!.ReadsFiles, providers.Find("fullfiles")!.ReadsFiles, providers.Find("nfo")!.ReadsFiles));
        Assert.Empty(await host.NoticesAsync(AddonErrors.LoadFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_key_owner_may_name_a_catalogue_provider(DatabaseKind kind)
    {
        var spec = new ProviderCaseSpec([new MetadataSpec("second", KeyOwner: "comicdb")], [new CatalogueSpec("comicdb")]);
        var (db, _) = await InstallAsync(kind, spec, Labels);

        await using var host = await AddonFixtures.StartAsync(db);

        Assert.Equal(["nfo", "tmdb", "bookdb", "second"], host.Host.Services.GetRequiredService<IMetadataProviderRegistry>().All.Select(p => p.Id));
        Assert.Equal("comicdb", host.Host.Services.GetRequiredService<IMetadataProviders>().Find("second")!.KeyOwner);
        Assert.Empty(await host.NoticesAsync(AddonErrors.LoadFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_photo_size_read_at_load_reaches_the_images_of_both_points(DatabaseKind kind)
    {
        var spec = new ProviderCaseSpec(
            [new MetadataSpec("comicdb", ImageSizes: ["small", "large"], PhotoSize: "large"), new MetadataSpec("second", ImageSizes: ["small", "large"])],
            [new CatalogueSpec("comicdb", ImageSizes: ["thin", "wide"], PhotoSize: "wide")]);
        var (db, _) = await InstallAsync(kind, spec, Labels);

        await using var host = await AddonFixtures.StartAsync(db);

        var metadata = host.Host.Services.GetRequiredService<IMetadataProviders>();
        var catalogue = host.Host.Services.GetRequiredService<ICatalogueProviders>();
        Assert.Equal(("large", null, "wide"),
            (metadata.Find("comicdb")!.Images!.PhotoSize, metadata.Find("second")!.Images!.PhotoSize, catalogue.Find("comicdb")!.Images!.PhotoSize));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task One_id_for_both_points_an_own_kind_and_a_declared_identity_key_load(DatabaseKind kind)
    {
        var spec = new ProviderCaseSpec(
            [
                new MetadataSpec("comicdb", ["comic", "movie"], ["comicdb"], [new MetadataOrdering("by-issue", "by-issue")], ["small", "large"]),
                new MetadataSpec("imdb", IdentityKeys: ["imdb"]),
            ],
            [
                new CatalogueSpec("comicdb", [Fresh(group: "comics", filter: new CatalogueLibraryFilter("isAnime", false))], "credit"),
                new CatalogueSpec("imdb"),
            ],
            Comics: true);
        var (db, _) = await InstallAsync(kind, spec, Labels);

        await using var host = await AddonFixtures.StartAsync(db);

        var registry = host.Host.Services.GetRequiredService<AddonRegistry>();
        Assert.True(registry.Find(LoaderContributionTests.AddonId) is not null,
            (await AddonFixtures.StateAsync(db, LoaderContributionTests.AddonId)).Reason);
        Assert.Equal([.. AddonFixtures.FirstPartyIds, AddonFixture.Library.Id, LoaderContributionTests.AddonId], registry.Addons.Select(a => a.Id));
        var metadata = host.Host.Services.GetRequiredService<IMetadataProviderRegistry>();
        Assert.Equal(
            [
                ("nfo", AddonFixtures.NfoId), ("tmdb", AddonFixtures.TmdbId), ("bookdb", AddonFixture.Library.Id), ("comicdb", LoaderContributionTests.AddonId),
                ("imdb", LoaderContributionTests.AddonId),
            ],
            metadata.All.Select(p => (p.Id, p.AddonId)));
        var comicdb = metadata.Find("comicdb")!;
        Assert.Equal(["comic", "movie"], comicdb.Kinds);
        Assert.Equal(["comicdb"], comicdb.IdentityKeys);
        Assert.Equal(["by-issue"], comicdb.Orderings);
        Assert.Equal(
            ["tmdb", "bookdb", "comicdb", "imdb"],
            host.Host.Services.GetRequiredService<ICatalogueProviderRegistry>().All.Select(p => p.Id));
    }
}
