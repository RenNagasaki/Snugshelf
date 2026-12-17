using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Cleanup;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Items;

namespace Snugshelf.IntegrationTests.Kinds;

/// <summary>
/// The JSON form of <c>ItemKind</c> (D165): the API answers the same <c>kind</c> values as before the value type, and an
/// <see cref="ItemView"/> and an <see cref="ItemCard"/> keep <c>"kind":"movie"</c> through a round trip with the host
/// options and with plain web defaults. Both providers.
/// </summary>
public sealed class KindJsonTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Plain = new(JsonSerializerDefaults.Web);

    private static string? KindOf(string json) => JsonNode.Parse(json)?["kind"]?.GetValue<string>();

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_view_and_card_keep_the_lowercase_kind(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var hostOptions = host.Host.Services.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var movie = await host.AddItemAsync(movies.Id, VideoKinds.Movie, "Arrival");
        var show = await host.AddItemAsync(shows.Id, VideoKinds.Show, "Dark");

        var viewJson = await (await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}")).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var pageJson = await (await host.SendAsync(HttpMethod.Get, "/items")).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var view = JsonSerializer.Deserialize<ItemView>(viewJson, hostOptions)!;
        var cards = JsonSerializer.Deserialize<ItemCardPage>(pageJson, hostOptions)!.Items;
        var card = cards.Single(c => c.Id == show.Id);

        Assert.Equal("movie", KindOf(viewJson));
        Assert.Equal(["movie", "show"], JsonNode.Parse(pageJson)!["items"]!.AsArray().Select(i => i!["kind"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        Assert.Equal(VideoKinds.Movie, view.Kind);
        Assert.Equal(VideoKinds.Show, card.Kind);
        Assert.Equal("movie", KindOf(JsonSerializer.Serialize(view, hostOptions)));
        Assert.Equal("movie", KindOf(JsonSerializer.Serialize(view, Plain)));
        Assert.Equal("show", KindOf(JsonSerializer.Serialize(card, hostOptions)));
        Assert.Equal("show", KindOf(JsonSerializer.Serialize(card, Plain)));
        Assert.Equal(VideoKinds.Movie, JsonSerializer.Deserialize<ItemView>(JsonSerializer.Serialize(view, Plain), Plain)!.Kind);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_operations_answer_season_episode_and_clip(DatabaseKind kind)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var clips = await host.CreateLibraryAsync("Filler", LibraryTypeNames.Clips, host.Folder("clips"), new { defaultAgeRating = 0 });
        var show = await host.AddItemAsync(shows.Id, VideoKinds.Show, "Dark");
        var season = await host.AddItemAsync(shows.Id, VideoKinds.Season, "Season 1", parentId: show.Id, index: 1);
        var episode = await host.AddItemAsync(shows.Id, VideoKinds.Episode, "Secrets", parentId: season.Id, index: 1);
        var clip = await host.AddItemAsync(clips.Id, VideoKinds.Clip, "Bumper");

        async Task<JsonNode> GetAsync(string url) =>
            JsonNode.Parse(await (await host.SendAsync(HttpMethod.Get, url)).Content.ReadAsStringAsync(ct))!;

        Assert.Equal("season", (await GetAsync($"/items/{season.Id}"))["kind"]!.GetValue<string>());
        Assert.Equal("episode", (await GetAsync($"/items/{episode.Id}"))["kind"]!.GetValue<string>());
        Assert.Equal("clip", (await GetAsync($"/items/{clip.Id}"))["kind"]!.GetValue<string>());
        Assert.Equal([(season.Id, "season")], (await GetAsync($"/items/{show.Id}/children")).AsArray().Select(c => (c!["id"]!.GetValue<Guid>(), c["kind"]!.GetValue<string>())));
        Assert.Equal([(episode.Id, "episode")], (await GetAsync($"/items/{season.Id}/children")).AsArray().Select(c => (c!["id"]!.GetValue<Guid>(), c["kind"]!.GetValue<string>())));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Keeps_export_writes_the_lowercase_kind(DatabaseKind kind)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var movie = await host.AddItemAsync(movies.Id, VideoKinds.Movie, "Arrival");
        var show = await host.AddItemAsync(shows.Id, VideoKinds.Show, "Dark");
        var t0 = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        await using var db = await host.ContextAsync();
        db.KeepMarks.Add(new KeepMark { ItemId = movie.Id, UserId = host.AdminId, CreatedAt = t0 });
        db.KeepMarks.Add(new KeepMark { ItemId = show.Id, UserId = host.AdminId, CreatedAt = t0.AddMinutes(1) });
        await db.SaveChangesAsync(ct);

        var export = (await new KeepExportPart().ExportAsync(db, host.AdminId, ct)).AsArray();

        Assert.Equal(
            [(movie.Id.ToString("D"), "movie"), (show.Id.ToString("D"), "show")],
            export.Select(e => (e!["itemId"]!.GetValue<string>(), e["kind"]!.GetValue<string>())));
    }
}
