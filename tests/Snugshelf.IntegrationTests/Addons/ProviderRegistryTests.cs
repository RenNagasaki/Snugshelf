using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Events;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Catalogue.Providers;
using Snugshelf.Core.Data;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Images;
using MoviesType = Snugshelf.Addons.Video.MoviesType;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The provider registries after start step 8a (D169): registry order, the "not active = absent" snapshot, default lists
/// that name a missing provider and the default ordering per library. Both providers.
/// </summary>
public sealed class ProviderRegistryTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ItemHost> StartAsync(DatabaseKind kind, Action<IServiceCollection>? services = null)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await AddonFixtures.InstallAsync(db, AddonFixture.Library);
        return await AddonFixtures.StartAsync(db, services);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task First_party_providers_come_first_then_addons_in_id_order_and_inactive_or_disabled_providers_are_absent(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var metadata = host.Host.Services.GetRequiredService<IMetadataProviderRegistry>();
        var catalogue = host.Host.Services.GetRequiredService<ICatalogueProviderRegistry>();
        var snapshots = host.Host.Services.GetRequiredService<IProviderSnapshots>();

        Assert.Equal(
            [("nfo", AddonFixtures.NfoId), ("tmdb", AddonFixtures.TmdbId), ("bookdb", AddonFixture.Library.Id), ("fullmeta", AddonFixture.Full.Id), ("fullfiles", AddonFixture.Full.Id)],
            metadata.All.Select(p => (p.Id, p.AddonId)));
        Assert.Equal([("tmdb", AddonFixtures.TmdbId), ("bookdb", AddonFixture.Library.Id)], catalogue.All.Select(p => (p.Id, p.AddonId)));
        Assert.True((metadata.IsFrozen, catalogue.IsFrozen) == (true, true));

        var first = await snapshots.TakeAsync(Ct);
        Assert.Equal(["bookdb", "fullfiles", "fullmeta", "nfo"], Ordered(first.ActiveMetadata));
        Assert.Equal(["bookdb"], Ordered(first.ActiveCatalogue));
        Assert.Equal(["nfo", "bookdb", "fullmeta", "fullfiles"], metadata.Active(first).Select(p => p.Id));

        Assert.Equal(HttpStatusCode.NoContent, (await host.FullAsync(HttpMethod.Post, "meta-mode/inactive")).StatusCode);
        var inactive = await snapshots.TakeAsync(Ct);
        Assert.Equal(["bookdb", "fullfiles", "nfo"], Ordered(inactive.ActiveMetadata));
        Assert.Equal(["bookdb"], Ordered(inactive.ActiveCatalogue));

        Assert.Equal(HttpStatusCode.OK,
            (await host.SendAsync(HttpMethod.Put, $"/addons/{AddonFixture.Library.Id}/enabled", new { enabled = false })).StatusCode);
        var disabled = await snapshots.TakeAsync(Ct);
        Assert.Equal(["fullfiles", "nfo"], Ordered(disabled.ActiveMetadata));
        Assert.Empty(disabled.ActiveCatalogue);
        Assert.False(catalogue.AnyActive(disabled));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_default_list_drops_missing_providers_and_those_that_serve_none_of_the_kinds_with_a_warning(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, s => s.AddSingleton<ILibraryType>(new ReelsType()));
        var metadata = host.Host.Services.GetRequiredService<IMetadataProviderRegistry>();

        Assert.Equal(["nfo"], metadata.EffectiveList(ReelsType.TypeName, null).Select(p => p.Id));
        Assert.Equal(["bookdb"], metadata.EffectiveList("books", null).Select(p => p.Id));
        var dropped = host.Host.Logs.Events
            .Where(e => e.MessageTemplate.Text.StartsWith("Library type {LibraryType} names the default metadata provider", StringComparison.Ordinal))
            .Select(e => (Text(e, "LibraryType"), Text(e, "ProviderId")))
            .ToList();
        Assert.Equal([(ReelsType.TypeName, "missing"), (ReelsType.TypeName, "bookdb")], dropped);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_default_ordering_follows_the_first_registered_provider_with_orderings_even_when_it_is_inactive(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var metadata = host.Host.Services.GetRequiredService<IMetadataProviderRegistry>();

        var books = await host.CreateLibraryAsync("Books", "books", host.Folder("books"),
            new JsonObject { ["metadataProviders"] = new JsonArray("bookdb"), ["language"] = "de", ["shelfColor"] = "red" });
        // A stored list naming an unregistered provider (the API refuses a new one, D169 (4)).
        var showsSettings = new JsonObject { ["MetadataProviders"] = new JsonArray("nfo", "tmdb", "missing") };
        var plain = await host.CreateLibraryAsync("Plain shows", VideoTypeNames.Shows, host.Folder("plain"));

        Assert.Equal(["Language", "MetadataProviders", "shelfColor"], books.Settings.Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Equal("[\"bookdb\"]", books.Settings["MetadataProviders"]!.ToJsonString());
        Assert.Equal(["nfo", "tmdb"], metadata.EffectiveList(VideoTypeNames.Shows, showsSettings).Select(p => p.Id));
        Assert.Equal(
            ("bookdb.volume", "tmdb.aired", "tmdb.aired"),
            (metadata.DefaultOrdering("books", books.Settings), metadata.DefaultOrdering(VideoTypeNames.Shows, showsSettings),
                metadata.DefaultOrdering(VideoTypeNames.Shows, plain.Settings)));
        Assert.False((await host.Host.Services.GetRequiredService<IProviderSnapshots>().TakeAsync(Ct)).IsMetadataActive("tmdb"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_addon_image_gets_a_signed_provider_url_in_a_size_it_serves(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        var urls = host.Host.Services.GetRequiredService<IProviderImageUrls>();
        var signer = host.Host.Services.GetRequiredService<IMediaUrlSigner>();
        var user = Guid.CreateVersion7();

        var url = urls.UrlFor(user, 0, "bookdb", "p1.png")!;

        var query = System.Web.HttpUtility.ParseQueryString(new Uri("http://host/" + url).Query);
        Assert.Equal(("api/v1/images/provider/bookdb/p1.png", "normal"), (url[..url.IndexOf('?', StringComparison.Ordinal)], query["size"]));
        Assert.Equal(MediaTokenStatus.Valid, signer.VerifyProviderImage(query["st"], ProviderImageUrls.Reference("bookdb", "normal", "p1.png"), 0));
        Assert.NotEqual(MediaTokenStatus.Valid, signer.VerifyProviderImage(query["st"], ProviderImageUrls.Reference("bookdb", "normal", "p2.png"), 0));
        Assert.Equal(url, urls.UrlFor(user, 0, "bookdb", "p1.png", "normal"));
        Assert.Null(urls.UrlFor(user, 0, "bookdb", "p1.png", "large"));
        Assert.Null(urls.UrlFor(user, 0, "bookdb", "a/b.png"));
        Assert.Null(urls.UrlFor(user, 0, "fullmeta", "p1.png"));
        Assert.Null(urls.UrlFor(user, 0, "missing", "p1.png"));
    }

    private static string[] Ordered(IEnumerable<string> ids) => [.. ids.Order(StringComparer.Ordinal)];

    private static string? Text(LogEvent e, string property) => (e.Properties[property] as ScalarValue)?.Value as string;

    /// <summary>A built-in type with the movie kinds whose default list names a missing provider and a books provider.</summary>
    private sealed class ReelsType : ILibraryType
    {
        public const string TypeName = "reels";

        private readonly MoviesType _movies = new();

        public string Name => TypeName;

        public IReadOnlyList<KindDescriptor> Kinds => _movies.Kinds;

        public IReadOnlyList<string> DefaultMetadataProviders { get; } = ["missing", "bookdb", "nfo"];

        public bool HasFolders => true;

        public bool HasItems => true;

        public ParsedPath? ParsePath(string relativePath) => null;

        public SettingsImpact LibrarySettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

        public SettingsImpact ItemSettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

        public SettingsProblem? ValidateLibrarySettings(JsonObject settings) => null;

        public SettingsProblem? ValidateItemSettings(string kind, JsonObject settings) => null;
    }
}
