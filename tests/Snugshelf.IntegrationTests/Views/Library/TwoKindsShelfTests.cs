using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Views.Kinds.Library;

namespace Snugshelf.IntegrationTests.Views.LibraryViews;

/// <summary>
/// The shelf and genre tabs of a type with two listed top-level kinds (work package m8-video-addon, scope 12), with
/// <see cref="RecordsAddon"/>: titles of both kinds without the listed groups and entries, and the source URLs of the
/// document answer the same ids and counts, over every page. Both providers.
/// </summary>
public sealed class TwoKindsShelfTests(PostgresFixture postgres)
{
    private const int Titles = 62;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Scene(ItemHost Host, ViewTestKit Kit, KitUser Admin, Guid Library, IReadOnlyList<Guid> Titles, IReadOnlyList<Guid> Jazz) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    /// <summary>
    /// <see cref="Titles"/> titles, alternately <c>record</c> and <c>cycle</c>, all with the genre Rock, the first two also
    /// Jazz. The first cycle has a listed group and entry with both genres, one title of the unlisted <c>sketch</c> has Rock.
    /// </summary>
    private async Task<Scene> StartAsync(DatabaseKind kind)
    {
        var (db, _) = await LoaderContributionTests.InstallCaseAsync(postgres, kind, typeof(RecordsAddon), new JsonObject
        {
            ["libraryTypes"] = new JsonArray(RecordsAddon.Records),
            ["engines"] = new JsonArray(Engines.AudioPlayer),
        }, new Dictionary<string, string> { ["en"] = """{ "libraryTypes.records": "Records" }""" }, ">=1.4 <2");
        var host = await AddonFixtures.StartAsync(db, null, ("Library:FileWatcher", "false"));
        var library = (await host.CreateLibraryAsync("Records", RecordsAddon.Records, host.Folder("records"))).Id;
        var now = DateTimeOffset.UtcNow;
        Item New(string itemKind, string title, Guid? parentId = null, int? index = null) => new()
        {
            LibraryId = library, ParentId = parentId, Kind = ItemKind.Parse(itemKind), Title = title, SortTitle = title, IndexNumber = index,
            AddedAt = now, CreatedAt = now, UpdatedAt = now,
        };
        var titles = Enumerable.Range(0, Titles)
            .Select(i => New(i % 2 == 0 ? "record" : "cycle", "Title " + i.ToString("00", CultureInfo.InvariantCulture))).ToList();
        var part = New("cycle-part", "Title 01 part", titles[1].Id, 1);
        var piece = New("cycle-piece", "Title 01 piece", part.Id, 1);
        var sketch = New("sketch", "Title 02 sketch");
        var rock = new Genre { Name = "Rock", NameKey = "rock" };
        var jazz = new Genre { Name = "Jazz", NameKey = "jazz" };
        await using (var context = await host.ContextAsync())
        {
            context.AddRange(titles);
            context.AddRange(part, piece, sketch, rock, jazz);
            context.AddRange(titles.Append(part).Append(piece).Append(sketch).Select(i => new ItemGenre { ItemId = i.Id, GenreId = rock.Id }));
            context.AddRange(new[] { titles[0], titles[1], part, piece }.Select(i => new ItemGenre { ItemId = i.Id, GenreId = jazz.Id }));
            await context.SaveChangesAsync(Ct);
        }
        var kit = await ViewTestKit.CreateAsync(host.Host, host.Client, TestAuth.Admin(host.AdminId));
        return new Scene(host, kit, new KitUser(host.AdminId, true), library, [.. titles.Select(t => t.Id)], [titles[0].Id, titles[1].Id]);
    }

    private static JsonObject Section(JsonObject document, string id) =>
        document["sections"]!.AsArray().Single(s => s!["id"]!.GetValue<string>() == id)!.AsObject();

    private static List<Guid> Ids(JsonNode list) => [.. list["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>())];

    private static async Task<JsonNode> ReadAsync(Scene scene, string url)
    {
        using var response = await scene.Host.SendAsync(HttpMethod.Get, url["/api/v1".Length..]);
        Assert.Equal((url, HttpStatusCode.OK), (url, response.StatusCode));
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
    }

    /// <summary>Checks the inline titles and the source URL of <paramref name="section"/>, then walks its <c>next</c> to the end.</summary>
    private static async Task AssertListAsync(Scene scene, JsonObject section, string url, int limit, IReadOnlyList<Guid> expected)
    {
        var data = section["data"]!;
        Assert.Equal(url, data["source"]!["url"]!.GetValue<string>());
        Assert.Equal(expected.Take(limit), Ids(data));
        Assert.Equal(expected.Take(limit), Ids(await ReadAsync(scene, url)));
        var walked = Ids(data);
        for (var next = data["source"]!["next"]?.GetValue<string>(); next is not null;)
        {
            Assert.StartsWith(url + "&cursor=", next, StringComparison.Ordinal);
            var page = await ReadAsync(scene, next);
            Assert.NotEmpty(Ids(page));
            walked.AddRange(Ids(page));
            next = page["nextCursor"]?.GetValue<string>() is { } cursor ? url + "&cursor=" + Uri.EscapeDataString(cursor) : null;
        }
        Assert.Equal(expected, walked);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_shelf_shows_the_titles_of_both_kinds_and_its_urls_answer_the_same(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind);
        var route = $"library/{scene.Library}/shelf";
        var items = $"/api/v1/items?libraryId={scene.Library}&topLevel=true";

        var shelf = (await scene.Kit.AssertRouteAsync(route, scene.Admin, "en"))[KitCatalogue.Full];
        await AssertListAsync(scene, Section(shelf, ShelfLibraryViewBuilder.GridSection), items + "&sort=title&limit=60", 60, scene.Titles);
        var jazz = await scene.Kit.GetAsync(route + "?genre=Jazz&desc=true", KitCatalogue.Full, scene.Admin, "en");
        await AssertListAsync(scene, Section(jazz, ShelfLibraryViewBuilder.GridSection), items + "&sort=title&desc=true&genre=Jazz&limit=60", 60,
            [.. scene.Jazz.Reverse()]);

        var facetsUrl = Section(shelf, ShelfLibraryViewBuilder.FiltersSection)["block"]!["props"]!["facetsUrl"]!.GetValue<string>();
        Assert.Equal($"/api/v1/items/facets?libraryId={scene.Library}&topLevel=true", facetsUrl);
        var facets = await ReadAsync(scene, facetsUrl);
        Assert.Equal(Titles, facets["total"]!.GetValue<int>());
        Assert.Equal([("Rock", Titles), ("Jazz", 2)], facets["genres"]!.AsArray().Select(g => (g!["value"]!.GetValue<string>(), g["count"]!.GetValue<int>())));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_genre_rows_count_and_list_the_titles_of_both_kinds(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind);
        var items = $"/api/v1/items?libraryId={scene.Library}&topLevel=true";

        var genres = (await scene.Kit.AssertRouteAsync($"library/{scene.Library}/genres", scene.Admin, "en"))[KitCatalogue.Full];

        Assert.Equal(["tabs", "genre-0", "genre-1"], genres["sections"]!.AsArray().Select(s => s!["id"]!.GetValue<string>()));
        Assert.Equal("Rock · 62 titles", Section(genres, "genre-0")["title"]!.GetValue<string>());
        Assert.Equal("Jazz · 2 titles", Section(genres, "genre-1")["title"]!.GetValue<string>());
        await AssertListAsync(scene, Section(genres, "genre-0"), items + "&genre=Rock&limit=20", 20, scene.Titles);
        await AssertListAsync(scene, Section(genres, "genre-1"), items + "&genre=Jazz&limit=20", 20, scene.Jazz);
    }
}

/// <summary>
/// The library type <c>records</c> with two listed top-level kinds (<c>record</c>, and <c>cycle</c> with a listed group and
/// entry) and the unlisted top-level kind <c>sketch</c>.
/// </summary>
public sealed class RecordsAddon : IAddon
{
    public const string Records = "records";

    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddLibraryType<RecordsType>(Records);
    }

    public sealed class RecordsType : TestLibraryType
    {
        public override string Name => Records;

        public override IReadOnlyList<KindDescriptor> Kinds { get; } =
        [
            new("record", KindRole.Standalone, KindFlags.Progress | KindFlags.Listed, engine: Engines.AudioPlayer),
            new("sketch", KindRole.Standalone, KindFlags.Progress, engine: Engines.AudioPlayer),
            new("cycle", KindRole.Series, KindFlags.Listed),
            new("cycle-part", KindRole.SeriesGroup, KindFlags.Listed),
            new("cycle-piece", KindRole.SeriesEntry, KindFlags.Progress | KindFlags.Listed, engine: Engines.AudioPlayer),
        ];
    }
}
