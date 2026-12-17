using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Metadata;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Items;
using Snugshelf.Streaming.Progress;
using static Snugshelf.IntegrationTests.Kinds.TestLibraryTypes;

namespace Snugshelf.IntegrationTests.Kinds;

/// <summary>
/// Play target, resume, next up, continue watching and the watched cascade decide by role and flag (D165): the test
/// library types with their own kind names behave like movies and shows. Both providers.
/// </summary>
public sealed class RoleProgressTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Runtime = TimeSpan.FromSeconds(1200);

    private sealed record Serie(Guid LibraryId, Item Show, Item Specials, Item Special, Item S1, Item S1E1, Item S1E2, Item S1E3);

    /// <summary>A <c>serie</c> with <c>staffel</c> 0 (one special) and <c>staffel</c> 1 (three entries), every <c>folge</c> with a file.</summary>
    private static async Task<Serie> SerieAsync(ItemHost host, string title = "Dark", Guid? libraryId = null)
    {
        var folder = host.Folder("serien");
        libraryId ??= (await host.CreateLibraryAsync("Serien", Serien, folder)).Id;
        var library = libraryId.Value;
        var show = await host.AddItemAsync(library, TestLibraryTypes.Serie, title);
        var specials = await host.AddItemAsync(library, Staffel, "Specials", show.Id, index: 0);
        var s1 = await host.AddItemAsync(library, Staffel, "Staffel 1", show.Id, index: 1);
        var special = await host.AddItemAsync(library, Folge, "S0E1", specials.Id, Path.Combine(folder, $"{title}-s0e1.mkv"), 1);
        var e1 = await host.AddItemAsync(library, Folge, "S1E1", s1.Id, Path.Combine(folder, $"{title}-s1e1.mkv"), 1);
        var e2 = await host.AddItemAsync(library, Folge, "S1E2", s1.Id, Path.Combine(folder, $"{title}-s1e2.mkv"), 2);
        var e3 = await host.AddItemAsync(library, Folge, "S1E3", s1.Id, Path.Combine(folder, $"{title}-s1e3.mkv"), 3);
        await RuntimeAsync(host, special.Id, e1.Id, e2.Id, e3.Id);
        return new Serie(library, show, specials, special, s1, e1, e2, e3);
    }

    private static async Task RuntimeAsync(ItemHost host, params Guid[] itemIds)
    {
        await using var db = await host.ContextAsync();
        await db.Items.Where(i => itemIds.Contains(i.Id)).ExecuteUpdateAsync(u => u.SetProperty(i => i.Runtime, Runtime), Ct);
    }

    private static async Task PlayedAsync(ItemHost host, Guid userId, Guid itemId, DateTimeOffset lastPlayedAt, long positionTicks, bool watched = false)
    {
        await using var db = await host.ContextAsync();
        db.UserItemStates.Add(new UserItemState
        {
            UserId = userId, ItemId = itemId, Watched = watched, LastPlayedAt = lastPlayedAt, PositionTicks = positionTicks, PlayCount = 1,
        });
        await db.SaveChangesAsync(Ct);
    }

    private static async Task<PlayTargetView> TargetAsync(ItemHost host, Guid itemId, Guid userId) =>
        await host.ReadAsync<PlayTargetView>(await host.SendAsync(HttpMethod.Get, $"/items/{itemId}/play-target", userId: userId));

    private static Task<HttpResponseMessage> PutStateAsync(ItemHost host, Guid itemId, Guid userId, object patch) =>
        host.SendAsync(HttpMethod.Put, $"/items/{itemId}/state", patch, userId);

    private static async Task<List<Guid>> HubAsync(ItemHost host, Guid userId, string key)
    {
        var response = await host.SendAsync(HttpMethod.Get, "/home", userId: userId);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        return [.. JsonNode.Parse(body)!["hubs"]!.AsArray().Where(h => h!["key"]!.GetValue<string>() == key)
            .SelectMany(h => h!["items"]!.AsArray()).Select(c => c!["id"]!.GetValue<Guid>())];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Play_target_skips_group_0_and_resumes_a_film_and_a_folge(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var serie = await SerieAsync(host);
        var filmFolder = host.Folder("filme");
        var films = await host.CreateLibraryAsync("Filme", Films, filmFolder);
        var film = await host.AddItemAsync(films.Id, Film, "Arrival", file: Path.Combine(filmFolder, "arrival.mkv"));
        await RuntimeAsync(host, film.Id);
        var user = await BrowseSeed.UserAsync(host, serie.LibraryId, films.Id);
        var now = DateTimeOffset.UtcNow;

        Assert.Equal(new PlayTargetView(serie.S1E1.Id, serie.S1.Id, 1, 1, false, 0, 1200, serie.S1.Id), await TargetAsync(host, serie.Show.Id, user));
        Assert.Equal(new PlayTargetView(film.Id, null, null, null, false, 0, 1200, null), await TargetAsync(host, film.Id, user));

        await PlayedAsync(host, user, film.Id, now, TimeSpan.FromSeconds(600).Ticks);
        await PlayedAsync(host, user, serie.S1E1.Id, now.AddDays(-1), 0, watched: true);
        await PlayedAsync(host, user, serie.S1E2.Id, now, TimeSpan.FromSeconds(300).Ticks);

        Assert.Equal(new PlayTargetView(film.Id, null, null, null, true, 6_000_000_000, 1200, null), await TargetAsync(host, film.Id, user));
        Assert.Equal(new PlayTargetView(serie.S1E2.Id, serie.S1.Id, 1, 2, true, 3_000_000_000, 1200, serie.S1.Id), await TargetAsync(host, serie.Show.Id, user));
        Assert.Equal(new PlayTargetView(serie.S1E2.Id, serie.S1.Id, 1, 2, true, 3_000_000_000, 1200, null), await TargetAsync(host, serie.S1.Id, user));
        Assert.Equal(new PlayTargetView(serie.Special.Id, serie.Specials.Id, 0, 1, false, 0, 1200, null), await TargetAsync(host, serie.Specials.Id, user));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Next_up_skips_group_0_and_continue_watching_keeps_only_progress_kinds(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var dark = await SerieAsync(host, "Dark");
        var only = await SerieAsync(host, "Only specials", dark.LibraryId);
        var finished = await SerieAsync(host, "Finished", dark.LibraryId);
        var filmFolder = host.Folder("filme");
        var films = await host.CreateLibraryAsync("Filme", Films, filmFolder);
        var film = await host.AddItemAsync(films.Id, Film, "Arrival", file: Path.Combine(filmFolder, "arrival.mkv"));
        var schnipselFolder = host.Folder("schnipsel");
        var schnipsel = await host.CreateLibraryAsync("Schnipsel", Schnipsel, schnipselFolder);
        var clip = await host.AddItemAsync(schnipsel.Id, SchnipselKind, "Ident", file: Path.Combine(schnipselFolder, "ident.mkv"));
        await RuntimeAsync(host, film.Id, clip.Id);
        var user = await BrowseSeed.UserAsync(host, dark.LibraryId, films.Id, schnipsel.Id);
        var now = DateTimeOffset.UtcNow;

        Assert.Equal(HttpStatusCode.OK, (await PutStateAsync(host, dark.S1E1.Id, user, new { watched = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PutStateAsync(host, only.Special.Id, user, new { watched = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PutStateAsync(host, finished.S1E3.Id, user, new { watched = true })).StatusCode);
        await PlayedAsync(host, user, film.Id, now.AddMinutes(-2), TimeSpan.FromSeconds(600).Ticks);
        await PlayedAsync(host, user, finished.S1E1.Id, now.AddMinutes(-1), TimeSpan.FromSeconds(60).Ticks);
        await PlayedAsync(host, user, clip.Id, now, TimeSpan.FromSeconds(30).Ticks);

        Assert.Equal([dark.S1E2.Id], await HubAsync(host, user, NextUpHub.Key));
        Assert.Equal([finished.S1E1.Id, film.Id], await HubAsync(host, user, ContinueWatchingHub.Key));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Watched_on_a_serie_and_a_staffel_cascades_to_its_folgen_and_a_schnipsel_has_no_state(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var serie = await SerieAsync(host);
        var schnipselFolder = host.Folder("schnipsel");
        var schnipsel = await host.CreateLibraryAsync("Schnipsel", Schnipsel, schnipselFolder);
        var clip = await host.AddItemAsync(schnipsel.Id, SchnipselKind, "Ident", file: Path.Combine(schnipselFolder, "ident.mkv"));
        var user = await BrowseSeed.UserAsync(host, serie.LibraryId, schnipsel.Id);
        var received = new List<ItemStateChangedEvent>();
        using var subscription = host.Host.Services.GetRequiredService<IEventBus>().Subscribe<ItemStateChangedEvent>(e =>
        {
            lock (received)
                received.Add(e);
        });

        var watched = await host.ReadAsync<UserStateView>(await PutStateAsync(host, serie.Show.Id, user, new { watched = true }));
        Assert.Equal((0, false), (watched.UnwatchedCount, watched.Watched));
        Guid[] folgen = [serie.Special.Id, serie.S1E1.Id, serie.S1E2.Id, serie.S1E3.Id];
        await using (var db = await host.ContextAsync())
        {
            Assert.Equal(folgen.Order(), (await db.PlayEvents.Where(e => e.UserId == user).Select(e => e.ItemId!.Value).ToListAsync(Ct)).Order());
            Assert.Equal(folgen.Order(), (await db.UserItemStates.Where(s => s.UserId == user && s.Watched).Select(s => s.ItemId).ToListAsync(Ct)).Order());
        }
        Assert.Equal(new[] { serie.Show.Id, serie.Specials.Id, serie.S1.Id }.Concat(folgen).Order(), Assert.Single(received).ItemIds.Order());

        Assert.Equal(3, (await host.ReadAsync<UserStateView>(await PutStateAsync(host, serie.S1.Id, user, new { watched = false }))).UnwatchedCount);
        await using (var db = await host.ContextAsync())
            Assert.Equal([serie.Special.Id], await db.UserItemStates.Where(s => s.UserId == user && s.Watched).Select(s => s.ItemId).ToListAsync(Ct));

        var refused = await PutStateAsync(host, clip.Id, user, new { watched = true });
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Equal(ItemErrors.NotFound, await ItemHost.CodeAsync(refused));
    }
}
