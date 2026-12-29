using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Data.Lifecycle;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Scanning.Probing;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Api;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// Library types through contract 1.3.0 (D168 (2)): the registry freezes right after start step 8a with the built-in
/// video types and the <c>books</c> type of the Library fixture, nothing resolved before reads it, the scanner imports
/// books through the addon's parser (a chain breaking decision 8 is a scan error of that file), the addon checks its
/// library settings and <c>listLibraryTypes</c> lists every type with labels. Both providers.
/// </summary>
public sealed class LibraryTypeTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A slot-12 step that records what the frozen registry answers for <c>books</c>.</summary>
    private sealed class RecordingStep(ILibraryTypeRegistry registry, IItemKinds kinds) : IStartupStep
    {
        public int Slot => StartupSlots.CleanupRuns;

        public string Name => "test-library-types";

        public (string? AddonId, bool KnowsBook)? Seen { get; private set; }

        public Task RunAsync(CancellationToken cancellationToken)
        {
            Seen = (registry.Find("books")?.AddonId, kinds.All.Contains(ItemKind.Parse("book")));
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Wraps the addon loader: before loading it resolves every singleton of the host, so a consumer that reads the
    /// registry in its constructor throws there.
    /// </summary>
    private sealed class ResolvingLoader(AddonLoader inner, IServiceProvider services, IReadOnlyList<Type> singletons) : IAddonLoader
    {
        public List<string> Failures { get; } = [];

        public bool FrozenBefore { get; private set; }

        public Task LoadAsync(CancellationToken cancellationToken)
        {
            FrozenBefore = services.GetRequiredService<ILibraryTypeRegistry>().IsFrozen;
            foreach (var type in singletons)
            {
                try
                {
                    _ = services.GetServices(type).ToList();
                }
                catch (Exception e) when (Describes(e))
                {
                    Failures.Add(type.FullName!);
                }
            }
            return inner.LoadAsync(cancellationToken);
        }

        private static bool Describes(Exception? e) =>
            e is not null && (e.Message.Contains("before start step 8a froze them", StringComparison.Ordinal) || Describes(e.InnerException));
    }

    private static async Task<HttpResponseMessage> GetAsync(ItemHost host, string url, string language, Guid? userId = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1" + url);
        request.Headers.Authorization = userId is { } id ? TestAuth.User(id) : TestAuth.Admin(host.AdminId);
        request.Headers.AcceptLanguage.ParseAdd(language);
        return await host.Client.SendAsync(request, Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_slot_12_step_sees_the_addon_type_and_no_singleton_reads_the_registry_while_it_is_built(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Library);
        ResolvingLoader? loader = null;

        await using var host = await AddonFixtures.StartAsync(db, s =>
        {
            s.AddSingleton<RecordingStep>();
            s.AddSingleton<IStartupStep>(sp => sp.GetRequiredService<RecordingStep>());
            var singletons = s.Where(d => d.Lifetime == ServiceLifetime.Singleton && !d.ServiceType.IsGenericTypeDefinition)
                .Select(d => d.ServiceType).Distinct().ToList();
            s.RemoveAll<IAddonLoader>();
            s.AddSingleton<AddonLoader>();
            s.AddSingleton<IAddonLoader>(sp => loader = new ResolvingLoader(sp.GetRequiredService<AddonLoader>(), sp, singletons));
        });

        Assert.NotNull(loader);
        Assert.False(loader.FrozenBefore);
        Assert.Empty(loader.Failures);
        Assert.Equal(("org.example.books", true), host.Host.Services.GetRequiredService<RecordingStep>().Seen);
        var registry = host.Host.Services.GetRequiredService<ILibraryTypeRegistry>();
        Assert.Equal(["movies", "shows", "clips", "youtube", "books"], registry.All.Select(h => h.LibraryType));
        Assert.Equal([ContentKind.Movie, ContentKind.Series, null], ((string[])["movies", "shows", "books"]).Select(registry.ContentKindOf));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_books_scan_imports_series_volume_books_and_a_booklet_and_refuses_a_chain_without_volume(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Library);
        await using var host = await AddonFixtures.StartAsync(db, s =>
        {
            s.AddSingleton<IMediaProbe>(new FakeProbe());
            s.AddSingleton<IJobHandler>(new Cleanup.ArrDelete.NoJob(JobKinds.MetadataRefresh));
        }, ("Library:FileWatcher", "false"));
        var folder = host.Folder("books");
        foreach (var file in (string[])["Saga/Volume 01/01 First.pdf", "Saga/Volume 01/02 Second.pdf", "Pamphlet.pdf", "Loose/03 Orphan.pdf"])
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, file))!);
            await File.WriteAllTextAsync(Path.Combine(folder, file), "pdf", Ct);
        }
        var library = await host.CreateLibraryAsync("Books", "books", folder);

        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Post, $"/libraries/{library.Id}/scan"), HttpStatusCode.Accepted);
        var job = await host.WaitForJobAsync(accepted.JobId);

        Assert.Equal("""{"parseErrors":1}""", job.Result);
        await using var context = await host.ContextAsync();
        var items = await context.Items.AsNoTracking().Where(i => i.LibraryId == library.Id).ToListAsync(Ct);
        string TreePath(Item item) => item.ParentId is { } parent ? TreePath(items.Single(i => i.Id == parent)) + "/" + item.Title : item.Title;
        Assert.Equal(
            [
                ("Pamphlet", "booklet", (int?)null),
                ("Saga", "book-series", null),
                ("Saga/Volume 01", "book-volume", 1),
                ("Saga/Volume 01/First", "book", 1),
                ("Saga/Volume 01/Second", "book", 2),
            ],
            items.Select(i => (TreePath(i), i.Kind.Value, i.IndexNumber)).OrderBy(i => i.Item1, StringComparer.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_addon_checks_the_library_settings_of_its_type(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Library);
        var folder = host.Folder("books");

        var refused = await host.SendAsync(HttpMethod.Post, "/libraries",
            new { name = "Books", type = "books", folders = new[] { folder }, settings = new { shelfColor = new string('r', 21) } });
        var created = await host.CreateLibraryAsync("Books", "books", folder, new { shelfColor = new string('r', 20) });

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("org.example.books.shelf_color_invalid", await ItemHost.CodeAsync(refused));
        Assert.Equal(new string('r', 20), created.Settings["shelfColor"]!.GetValue<string>());
        Assert.True(created.TypeAvailable);
        Assert.Null(created.ArrKind);
        // Third-party types get their keys as sent, first-party and built-in types keep the upper-case first letter their handlers read.
        var clips = await host.CreateLibraryAsync("Filler", VideoTypeNames.Clips, host.Folder("clips"), new { defaultAgeRating = 16 });
        await using var db = await host.ContextAsync();
        var stored = await db.Libraries.AsNoTracking().Where(l => l.Id == created.Id || l.Id == clips.Id).ToDictionaryAsync(l => l.Id, l => l.Settings, Ct);
        Assert.Equal(($$"""{"shelfColor":"{{new string('r', 20)}}"}""", """{"DefaultAgeRating":16}"""), (stored[created.Id], stored[clips.Id]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task List_library_types_names_every_type_with_labels_capabilities_and_kinds_for_any_signed_in_user(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Library);
        var user = await host.AddUserAsync();

        var english = JsonNode.Parse(await (await GetAsync(host, "/library-types", "en", user)).Content.ReadAsStringAsync(Ct))!;
        var german = JsonNode.Parse(await (await GetAsync(host, "/library-types", "de")).Content.ReadAsStringAsync(Ct))!;

        var types = english["types"]!.AsArray();
        Assert.Equal(
            [
                ("movies", AddonFixtures.VideoId, "Movies", "Filme"),
                ("shows", AddonFixtures.VideoId, "Shows", "Serien"),
                ("clips", AddonFixtures.VideoId, "Filler", "Füllmaterial"),
                ("youtube", AddonFixtures.YouTubeId, "YouTube", "YouTube"),
                ("books", "org.example.books", "Books", "Bücher"),
            ],
            types.Select((t, i) => ((string)t!["name"]!, (string?)t["addonId"], (string)t["label"]!, (string)german["types"]![i]!["label"]!)));
        Assert.Equal(
            [
                ("movies", true, true, true, false, false, "movie"),
                ("shows", true, true, true, false, true, "series"),
                ("clips", true, true, false, true, false, (string?)null),
                ("youtube", false, false, false, false, false, null),
                ("books", true, true, true, false, true, null),
            ],
            types.Select(t => ((string)t!["name"]!, (bool)t["hasFolders"]!, (bool)t["hasItems"]!, (bool)t["listed"]!, (bool)t["fillerCapable"]!,
                (bool)t["series"]!, (string?)t["contentKind"])));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""
            [
              { "name": "book-series", "role": "series", "flags": ["listed"], "contentKind": null, "engine": null },
              { "name": "book-volume", "role": "seriesGroup", "flags": ["listed"], "contentKind": null, "engine": null },
              { "name": "book", "role": "seriesEntry", "flags": ["progress", "listed"], "contentKind": null, "engine": "page-reader" },
              { "name": "booklet", "role": "standalone", "flags": ["progress", "listed"], "contentKind": null, "engine": "page-reader" }
            ]
            """), types[4]!["kinds"]), types[4]!["kinds"]!.ToJsonString());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""
            [{ "name": "movie", "role": "standalone", "flags": ["progress", "listed"], "contentKind": "movie", "engine": "video-player" }]
            """), types[0]!["kinds"]), types[0]!["kinds"]!.ToJsonString());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task List_library_types_needs_a_sign_in(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);

        var response = await host.Client.GetAsync("/api/v1/library-types", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
