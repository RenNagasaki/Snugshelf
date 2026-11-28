using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Items;

namespace Snugshelf.IntegrationTests.Items;

/// <summary>
/// <c>GET /items/{id}/play-target</c> (D122): Film und Episode mit Datei sind ihr eigenes Ziel, Serie und Staffel die erste
/// ungesehene Folge mit Datei (Specials nur ohne andere Folgen, alles gesehen = die erste). Auf beiden Providern.
/// </summary>
public sealed class PlayTargetTests(PostgresFixture postgres)
{
    private static Task<HttpResponseMessage> TargetAsync(ItemHost host, Guid itemId, Guid userId) =>
        host.SendAsync(HttpMethod.Get, $"/items/{itemId}/play-target", userId: userId);

    private static async Task<Guid> TargetIdAsync(ItemHost host, Guid itemId, Guid userId) =>
        (await host.ReadAsync<PlayTargetView>(await TargetAsync(host, itemId, userId))).ItemId;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Movies_play_themselves_only_with_a_file(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        var other = await host.CreateLibraryAsync("Other", ItemHost.Movies, host.Folder("other"));
        var withFile = await host.AddItemAsync(library.Id, ItemKind.Movie, "File", file: Path.Combine(folder, "a.mkv"));
        var withoutFile = await host.AddItemAsync(library.Id, ItemKind.Movie, "No file");
        var invisible = await host.AddItemAsync(other.Id, ItemKind.Movie, "Elsewhere", file: Path.Combine(host.Folder("other"), "b.mkv"));
        var user = await BrowseSeed.UserAsync(host, library.Id);

        Assert.Equal(withFile.Id, await TargetIdAsync(host, withFile.Id, user));
        var conflict = await TargetAsync(host, withoutFile.Id, user);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal(PlayTargetRules.NothingToPlayCode, await ItemHost.CodeAsync(conflict));
        var hidden = await TargetAsync(host, invisible.Id, user);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(ItemErrors.NotFound, await ItemHost.CodeAsync(hidden));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Shows_and_seasons_play_the_first_unwatched_episode_with_a_file(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var folder = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, folder);
        var show = await host.AddItemAsync(library.Id, ItemKind.Show, "Show");
        var specials = await host.AddItemAsync(library.Id, ItemKind.Season, "Specials", show.Id, index: 0);
        var s1 = await host.AddItemAsync(library.Id, ItemKind.Season, "S1", show.Id, index: 1);
        var s2 = await host.AddItemAsync(library.Id, ItemKind.Season, "S2", show.Id, index: 2);
        await host.AddItemAsync(library.Id, ItemKind.Episode, "S0E1", specials.Id, Path.Combine(folder, "s0e1.mkv"), 1);
        var s1e1 = await host.AddItemAsync(library.Id, ItemKind.Episode, "S1E1", s1.Id, Path.Combine(folder, "s1e1.mkv"), 1);
        var s1e2 = await host.AddItemAsync(library.Id, ItemKind.Episode, "S1E2", s1.Id, Path.Combine(folder, "s1e2.mkv"), 2);
        await host.AddItemAsync(library.Id, ItemKind.Episode, "S1E3 without file", s1.Id, index: 3);
        var s2e1 = await host.AddItemAsync(library.Id, ItemKind.Episode, "S2E1", s2.Id, Path.Combine(folder, "s2e1.mkv"), 1);
        var user = await BrowseSeed.UserAsync(host, library.Id);

        Assert.Equal(s1e1.Id, await TargetIdAsync(host, show.Id, user));
        await BrowseSeed.StateAsync(host, user, s1e1.Id, watched: true);
        Assert.Equal(s1e2.Id, await TargetIdAsync(host, show.Id, user));
        Assert.Equal(s1e2.Id, await TargetIdAsync(host, s1.Id, user));
        Assert.Equal(s2e1.Id, await TargetIdAsync(host, s2.Id, user));

        // S1E3 hat keine Datei, das Special zählt nicht: als Nächstes S2E1, danach wieder von vorn.
        await BrowseSeed.StateAsync(host, user, s1e2.Id, watched: true);
        Assert.Equal(s2e1.Id, await TargetIdAsync(host, show.Id, user));
        Assert.Equal(s1e1.Id, await TargetIdAsync(host, s1.Id, user));
        await BrowseSeed.StateAsync(host, user, s2e1.Id, watched: true);
        Assert.Equal(s1e1.Id, await TargetIdAsync(host, show.Id, user));

        // Fremder Gesehen-Stand zählt nicht.
        var other = await BrowseSeed.UserAsync(host, library.Id);
        Assert.Equal(s1e1.Id, await TargetIdAsync(host, show.Id, other));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Specials_play_when_there_is_nothing_else_and_empty_seasons_conflict(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var folder = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, folder);
        var show = await host.AddItemAsync(library.Id, ItemKind.Show, "Only specials");
        var specials = await host.AddItemAsync(library.Id, ItemKind.Season, "Specials", show.Id, index: 0);
        var empty = await host.AddItemAsync(library.Id, ItemKind.Season, "S1", show.Id, index: 1);
        await host.AddItemAsync(library.Id, ItemKind.Episode, "Missing", empty.Id, index: 1);
        var special = await host.AddItemAsync(library.Id, ItemKind.Episode, "S0E1", specials.Id, Path.Combine(folder, "s0e1.mkv"), 1);
        var user = await BrowseSeed.UserAsync(host, library.Id);

        Assert.Equal(special.Id, await TargetIdAsync(host, show.Id, user));
        var conflict = await TargetAsync(host, empty.Id, user);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal(PlayTargetRules.NothingToPlayCode, await ItemHost.CodeAsync(conflict));
    }
}
