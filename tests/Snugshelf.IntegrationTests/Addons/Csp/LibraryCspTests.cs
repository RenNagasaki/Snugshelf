using System.Net;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.Api;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Http;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Settings;
using Snugshelf.Server.Tests.Addons.Packages;
using Snugshelf.Tests.Shared.FirstParty;

namespace Snugshelf.IntegrationTests.Addons.Csp;

/// <summary>
/// The CSP sources of the FirstParty fixture (<c>AddLibraryCspSource</c>, contract 1.8.0): only while a library of its type
/// <c>shelves</c> exists and the addon is enabled, followed by the next response, next to those of the real addons.
/// Both providers.
/// </summary>
public sealed class LibraryCspTests(PostgresFixture postgres)
{
    private const string Shelves = "shelves";

    private const string Plain = SnugshelfSecurity.ContentSecurityPolicy;
    private const string WithTrailers = SnugshelfSecurity.ContentSecurityPolicyWithTrailers;

    private const string Before = "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self'; img-src 'self' data: blob:";
    private const string After = "; media-src 'self' blob:; connect-src 'self'; font-src 'self'; worker-src 'self' blob:; manifest-src 'self'; "
        + "object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'; frame-src ";
    private const string Covers = " https://covers.example.org";
    private const string Player = "https://www.youtube-nocookie.com";
    private const string Reader = "https://reader.example.org";

    /// <summary>The policy with a YouTube library, written out: the addon's sources give exactly the bytes of the former core rule.</summary>
    internal const string WithYouTube =
        "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self'; img-src 'self' data: blob: https://i.ytimg.com https://yt3.ggpht.com https://yt3.googleusercontent.com; "
        + "media-src 'self' blob:; connect-src 'self'; font-src 'self'; worker-src 'self' blob:; manifest-src 'self'; object-src 'none'; "
        + "base-uri 'self'; form-action 'self'; frame-ancestors 'none'; frame-src https://www.youtube-nocookie.com";

    private const string PlainWithShelves = Before + Covers + After + Reader;
    private const string TrailersWithShelves = Before + Covers + After + Player + " " + Reader;

    // Sources follow the load order, first-party addons by id: the fixture stands before snugshelf.youtube.
    private const string ShelvesThenYouTube = Before + Covers + " https://i.ytimg.com https://yt3.ggpht.com https://yt3.googleusercontent.com" + After;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(FirstPartyHost First, string Bundle, ItemHost Host)> StartAsync(DatabaseKind kind)
    {
        var first = await FirstPartyHost.CreateAsync(kind, postgres);
        var signed = new TestPackageOptions { SigningKey = FirstPartyHost.BundleKey };
        var bundle = first.Bundle(FirstPartyHost.BundleKey,
            [(FirstPartyHost.FileName, first.Package()), .. BundledAddonPaths.All.Select((addon, i) => ($"default-{i}.snugaddon", TestPackages.Build(addon, signed)))]);
        return (first, bundle, await first.StartAsync(bundle));
    }

    private static async Task<string> CspAsync(ItemHost host, string path = "/api/v1/system/info")
    {
        using var response = await host.Client.GetAsync(path, Ct);
        return response.Headers.GetValues("Content-Security-Policy").Single();
    }

    private static async Task<Guid> CreateAsync(ItemHost host, string type) =>
        (await host.ReadAsync<LibraryView>(await host.SendAsync(HttpMethod.Post, "/libraries", new { name = type, type, folders = Array.Empty<string>() }),
            HttpStatusCode.Created)).Id;

    private static async Task EnableAsync(ItemHost host, bool enabled)
    {
        using var response = await host.SendAsync(HttpMethod.Put, $"/addons/{FirstPartyHost.Id}/enabled", new { enabled });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task TrailersAsync(ItemHost host, bool enabled)
    {
        using var response = await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", trailerEmbedEnabled = enabled });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task MarkDeletingAsync(ItemHost host, Guid library)
    {
        await using var db = await host.ContextAsync();
        await db.Libraries.Where(l => l.Id == library).ExecuteUpdateAsync(s => s.SetProperty(l => l.DeletingAt, DateTimeOffset.UtcNow), Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_sources_follow_the_library_and_the_enabled_addon_with_the_next_response(DatabaseKind kind)
    {
        var (_, _, host) = await StartAsync(kind);
        await using var running = host;

        var without = await CspAsync(host);
        var library = await CreateAsync(host, Shelves);
        var with = await CspAsync(host);
        var onPage = await CspAsync(host, "/");
        await EnableAsync(host, false);
        var disabled = await CspAsync(host);
        await EnableAsync(host, true);
        var enabledAgain = await CspAsync(host);
        using var deleted = await host.SendAsync(HttpMethod.Delete, $"/libraries/{library}");
        var deleting = await CspAsync(host);

        Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
        Assert.Equal([WithTrailers, TrailersWithShelves, TrailersWithShelves, WithTrailers, TrailersWithShelves, WithTrailers],
            [without, with, onPage, disabled, enabledAgain, deleting]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_sources_extend_the_policy_of_every_combination_of_trailers_and_youtube_library(DatabaseKind kind)
    {
        var (_, _, host) = await StartAsync(kind);
        await using var running = host;

        await CreateAsync(host, Shelves);
        await TrailersAsync(host, false);
        var plain = await CspAsync(host);
        await CreateAsync(host, AddonFixtures.YouTubeType);
        var youTube = await CspAsync(host);
        await TrailersAsync(host, true);
        var both = await CspAsync(host);
        await EnableAsync(host, false);
        var addonOff = await CspAsync(host);

        Assert.Equal([PlainWithShelves, ShelvesThenYouTube + Reader + " " + Player, ShelvesThenYouTube + Player + " " + Reader, WithYouTube],
            [plain, youTube, both, addonOff]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task With_the_real_addons_the_header_is_the_former_one_for_every_combination_of_trailers_and_youtube_library(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);

        var trailers = await CspAsync(host);
        await TrailersAsync(host, false);
        var plain = await CspAsync(host);
        var library = await CreateAsync(host, AddonFixtures.YouTubeType);
        var youTube = await CspAsync(host);
        await TrailersAsync(host, true);
        var both = await CspAsync(host);
        using var deleted = await host.SendAsync(HttpMethod.Delete, $"/libraries/{library}");
        var removed = await CspAsync(host);

        Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
        Assert.Equal([WithTrailers, Plain, WithYouTube, WithYouTube, WithTrailers], [trailers, plain, youTube, both, removed]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_library_being_deleted_does_not_count_until_the_deletion_is_cancelled(DatabaseKind kind)
    {
        var (_, _, host) = await StartAsync(kind);
        await using var running = host;
        var library = await CreateAsync(host, Shelves);
        await MarkDeletingAsync(host, library);
        await EnableAsync(host, false);
        await EnableAsync(host, true);

        var deleting = await CspAsync(host);
        using var cancelled = await host.SendAsync(HttpMethod.Post, $"/libraries/{library}/cancel-delete");
        var back = await CspAsync(host);

        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal([WithTrailers, TrailersWithShelves], [deleting, back]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_addon_that_is_not_loaded_gives_no_source_to_its_existing_library(DatabaseKind kind)
    {
        var (first, bundle, host) = await StartAsync(kind);
        await CreateAsync(host, Shelves);
        await EnableAsync(host, false);
        await host.StopAsync();
        await using var again = await first.StartAsync(bundle);

        var notLoaded = await CspAsync(again);
        await EnableAsync(again, true);
        var enabledForTheNextStart = await CspAsync(again);

        Assert.Equal([WithTrailers, WithTrailers], [notLoaded, enabledForTheNextStart]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_admin_list_names_the_library_sources(DatabaseKind kind)
    {
        var (_, _, host) = await StartAsync(kind);
        await using var running = host;

        var list = await host.ReadAsync<AddonListView>(await host.SendAsync(HttpMethod.Get, "/addons"));

        Assert.Equal(["img-src covers.example.org", "frame-src reader.example.org"], list.Addons.Single(a => a.Id == FirstPartyHost.Id).CspSources);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_snapshot_reads_the_database_once_until_a_refresh(DatabaseKind kind)
    {
        var (_, _, host) = await StartAsync(kind);
        await using var running = host;
        await CreateAsync(host, Shelves);
        var services = new OverriddenServices(host.Host.Services);
        var snapshot = new ServerSettingsSnapshot(services);

        var first = await snapshot.ContentSecurityPolicyAsync(Ct);
        var reads = services.DatabaseReads;
        var second = await snapshot.ContentSecurityPolicyAsync(Ct);
        var readsAfterSecond = services.DatabaseReads;
        await snapshot.RefreshLibrarySourcesAsync(Ct);

        Assert.Equal(TrailersWithShelves, first);
        Assert.Same(first, second);
        Assert.Equal((2, 2, 3), (reads, readsAfterSecond, services.DatabaseReads));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failed_read_gives_the_base_policy_first_and_the_last_policy_later_and_is_repeated(DatabaseKind kind)
    {
        var (_, _, host) = await StartAsync(kind);
        await using var running = host;
        var library = await CreateAsync(host, Shelves);
        var services = new OverriddenServices(host.Host.Services) { DatabaseFails = true };
        var snapshot = new ServerSettingsSnapshot(services);

        var failedFirst = await snapshot.ContentSecurityPolicyAsync(Ct);
        services.DatabaseFails = false;
        var read = await snapshot.ContentSecurityPolicyAsync(Ct);
        await MarkDeletingAsync(host, library);
        services.DatabaseFails = true;
        await snapshot.RefreshLibrarySourcesAsync(Ct);
        var failedRefresh = await snapshot.ContentSecurityPolicyAsync(Ct);
        services.DatabaseFails = false;
        var repeated = await snapshot.ContentSecurityPolicyAsync(Ct);

        Assert.Equal([WithTrailers, TrailersWithShelves, TrailersWithShelves, WithTrailers], [failedFirst, read, failedRefresh, repeated]);
    }

    /// <summary>The refresh of "enabled" started first but its answer arrives after the refresh of "disabled".</summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_older_read_that_ends_last_does_not_overwrite_the_newer_one(DatabaseKind kind)
    {
        var (_, _, host) = await StartAsync(kind);
        await using var running = host;
        await CreateAsync(host, Shelves);
        var availability = new HeldAvailability();
        var snapshot = new ServerSettingsSnapshot(new OverriddenServices(host.Host.Services) { Availability = availability });

        var older = snapshot.RefreshLibrarySourcesAsync(Ct);
        var olderAnswer = await availability.NextCallAsync();
        var newer = snapshot.RefreshLibrarySourcesAsync(Ct);
        var newerAnswer = await availability.NextCallAsync();
        newerAnswer.SetResult([]);
        await newer;
        olderAnswer.SetResult([FirstPartyHost.Id]);
        await older;

        Assert.Equal(WithTrailers, await snapshot.ContentSecurityPolicyAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Until_the_addon_registry_is_sealed_the_policy_has_no_addon_source(DatabaseKind kind)
    {
        var (_, _, host) = await StartAsync(kind);
        await using var running = host;
        await CreateAsync(host, Shelves);
        var registry = new AddonRegistry();
        registry.Commit(host.Host.Services.GetRequiredService<AddonRegistry>().Find(FirstPartyHost.Id)!);
        var snapshot = new ServerSettingsSnapshot(new OverriddenServices(host.Host.Services) { Registry = registry });

        var starting = await snapshot.ContentSecurityPolicyAsync(Ct);
        registry.Seal();
        var started = await snapshot.ContentSecurityPolicyAsync(Ct);

        Assert.Equal([WithTrailers, TrailersWithShelves], [starting, started]);
    }

    /// <summary>The host's services with replaced parts; counts and fails the reads of the snapshot.</summary>
    private sealed class OverriddenServices(IServiceProvider inner) : IServiceProvider
    {
        public bool DatabaseFails { get; set; }

        public int DatabaseReads { get; private set; }

        public IAddonAvailability? Availability { get; init; }

        public AddonRegistry? Registry { get; init; }

        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(IDbContextFactory<SnugshelfDbContext>))
            {
                DatabaseReads++;
                if (DatabaseFails)
                    throw new InvalidOperationException("database unreachable");
            }
            if (serviceType == typeof(IAddonAvailability) && Availability is not null)
                return Availability;
            return serviceType == typeof(AddonRegistry) && Registry is not null ? Registry : inner.GetService(serviceType);
        }
    }

    /// <summary>Every call waits until the test answers it.</summary>
    private sealed class HeldAvailability : IAddonAvailability
    {
        private readonly Channel<TaskCompletionSource<IReadOnlyList<string>>> _calls = Channel.CreateUnbounded<TaskCompletionSource<IReadOnlyList<string>>>();

        public async Task<TaskCompletionSource<IReadOnlyList<string>>> NextCallAsync() => await _calls.Reader.ReadAsync(Ct).AsTask().WaitAsync(ItemHost.Wait, Ct);

        public Task<IReadOnlyList<string>> ForAsync(string key, CancellationToken cancellationToken = default)
        {
            var answer = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.True(_calls.Writer.TryWrite(answer));
            return answer.Task;
        }

        public Task<AddonAvailabilitySnapshot> SnapshotAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
