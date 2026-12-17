using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Playback;
using Snugshelf.Data.Home;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Home;
using Snugshelf.Server.Api;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Users;

namespace Snugshelf.IntegrationTests.Home;

/// <summary>
/// Per-user home carousel choice (D152): <c>homeCarousel</c> in <c>/users/me</c>, <c>PUT /users/me/home-carousel</c>, the event
/// <c>home-carousel</c> and the seeded random <c>featured</c> hub with its library set. Both providers.
/// </summary>
public sealed class HomeCarouselChoiceTests(PostgresFixture postgres)
{
    private const string Path = "/users/me/home-carousel";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FixedSeed(int seed) : IHomeSeedSource
    {
        public int Next() => seed;
    }

    private static async Task<UserView> MeAsync(ItemHost host, Guid? user = null) =>
        await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Get, "/users/me", userId: user));

    private static async Task<HomeCarouselChoice> PutAsync(ItemHost host, object body, Guid? user = null) =>
        await host.ReadAsync<HomeCarouselChoice>(await host.SendAsync(HttpMethod.Put, Path, body, user));

    private static async Task<HomeHubView?> FeaturedAsync(ItemHost host, Guid? user = null, string query = "") =>
        (await host.ReadAsync<HomeView>(await host.SendAsync(HttpMethod.Get, "/home" + query, userId: user))).Hubs.SingleOrDefault(h => h.Key == FeaturedHub.Key);

    private static async Task<Guid[]> RandomIdsAsync(ItemHost host, Guid? user, int seed)
    {
        var hub = await FeaturedAsync(host, user, $"?seed={seed}");
        Assert.NotNull(hub);
        Assert.Equal(HomeCarouselModes.Random, hub.Mode);
        return [.. hub.Items.Select(i => i.Id)];
    }

    private static async Task<HttpResponseMessage> SendRawAsync(ItemHost host, HttpMethod method, string url, Guid? user, string? json)
    {
        var request = new HttpRequestMessage(method, "/api/v1" + url);
        request.Headers.Authorization = user is { } id ? TestAuth.User(id) : TestAuth.Admin(host.AdminId);
        if (json is not null)
            request.Content = new StringContent(json, MediaTypeHeaderValue.Parse("application/json"));
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<SseReader> EventsAsync(ItemHost host, Guid user)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events");
        request.Headers.Authorization = TestAuth.User(user);
        var response = await host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reader = new SseReader(await response.Content.ReadAsStreamAsync(Ct));
        Assert.Equal("connected", (await reader.ReadAsync(Ct)).Comment);
        return reader;
    }

    private static async Task<HomeCarouselChoice> NextChoiceEventAsync(SseReader reader)
    {
        var item = await reader.ReadEventAsync(Ct);
        Assert.Equal("home-carousel", item.Event);
        var data = JsonDocument.Parse(item.Data!).RootElement;
        return new(data.GetProperty("mode").GetString()!, [.. data.GetProperty("libraryIds").EnumerateArray().Select(e => e.GetGuid())]);
    }

    private static void AssertChoice(string mode, Guid[] libraryIds, HomeCarouselChoice? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(mode, actual.Mode);
        Assert.Equal(libraryIds, actual.LibraryIds);
    }

    /// <summary>Movies M1..M11 and the series "Show" with one visible episode are the 12 candidates; the rest never are.</summary>
    private sealed record Seeded(Guid Id, Guid[] Candidates, Guid[] Excluded);

    private static async Task<Seeded> SeedLibraryAsync(ItemHost host, string name)
    {
        var library = await host.CreateLibraryAsync(name, ItemHost.Movies, host.Folder(name));
        var movies = await BrowseSeed.AddAsync(host, library.Id, [.. Enumerable.Range(1, 11).Select(n => new SeedItem($"{name} M{n}", AgeRating: 12))]);
        var adult = (await BrowseSeed.AddAsync(host, library.Id, new SeedItem($"{name} Adult", AgeRating: 18)))[0];
        var removed = (await BrowseSeed.AddAsync(host, library.Id, new SeedItem($"{name} Removed", AgeRating: 0, RemovedAt: DateTimeOffset.UtcNow)))[0];
        var show = (await BrowseSeed.AddAsync(host, library.Id, new SeedItem($"{name} Show", VideoKinds.Show, AgeRating: 12)))[0];
        var season = (await BrowseSeed.AddAsync(host, library.Id, new SeedItem("S1", VideoKinds.Season, ParentId: show.Id, Index: 1, AgeRating: 12)))[0];
        await BrowseSeed.AddAsync(host, library.Id, new SeedItem("E1", VideoKinds.Episode, ParentId: season.Id, Index: 1, AgeRating: 12));
        var empty = (await BrowseSeed.AddAsync(host, library.Id, new SeedItem($"{name} Empty", VideoKinds.Show, AgeRating: 12)))[0];
        var emptySeason = (await BrowseSeed.AddAsync(host, library.Id, new SeedItem("S1", VideoKinds.Season, ParentId: empty.Id, Index: 1, AgeRating: 12)))[0];
        await BrowseSeed.AddAsync(host, library.Id,
            new SeedItem("E1", VideoKinds.Episode, ParentId: emptySeason.Id, Index: 1, AgeRating: 18),
            new SeedItem("E2", VideoKinds.Episode, ParentId: emptySeason.Id, Index: 2, AgeRating: 12, RemovedAt: DateTimeOffset.UtcNow));
        return new Seeded(library.Id, [.. movies.Select(m => m.Id), show.Id], [adult.Id, removed.Id, empty.Id]);
    }

    private static async Task<Guid> UserWithMaxAgeAsync(ItemHost host, params Guid[] libraries)
    {
        var user = await BrowseSeed.UserAsync(host, libraries);
        await using (var db = await host.ContextAsync())
            await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(u => u.SetProperty(x => x.MaxAge, 12), Ct);
        BrowseSeed.InvalidateVisibility(host);
        return user;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_new_user_and_a_guest_get_newest_without_libraries(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var guest = await host.AddUserAsync();
        await using (var db = await host.ContextAsync())
            await db.Users.Where(u => u.Id == guest).ExecuteUpdateAsync(u => u.SetProperty(x => x.IsGuest, true), Ct);

        foreach (var id in new[] { user, guest })
            AssertChoice(HomeCarouselModes.Newest, [], (await MeAsync(host, id)).HomeCarousel);
        Assert.Equal(HomeCarouselModes.Random, (await PutAsync(host, new { mode = "random" }, guest)).Mode);
        Assert.Equal(HomeCarouselModes.Random, (await MeAsync(host, guest)).HomeCarousel!.Mode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_choice_is_stored_deduplicated_per_user_and_survives_playback_prefs(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var a = await host.CreateLibraryAsync("A", ItemHost.Movies, host.Folder("a"));
        var b = await host.CreateLibraryAsync("B", ItemHost.Movies, host.Folder("b"));
        var user = await BrowseSeed.UserAsync(host, a.Id, b.Id);
        var other = await BrowseSeed.UserAsync(host, a.Id, b.Id);

        var stored = await PutAsync(host, new { mode = "random", libraryIds = new[] { b.Id, a.Id, b.Id } }, user);
        Assert.Equal(HomeCarouselModes.Random, stored.Mode);
        Assert.Equal([b.Id, a.Id], stored.LibraryIds);
        AssertChoice(HomeCarouselModes.Random, [b.Id, a.Id], (await MeAsync(host, user)).HomeCarousel);
        Assert.Equal(HomeCarouselModes.Newest, (await MeAsync(host, other)).HomeCarousel!.Mode);
        Assert.Empty((await MeAsync(host, other)).HomeCarousel!.LibraryIds);

        var prefs = new PlaybackPrefs(AudioLang: "ger");
        var updated = await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Put, "/users/me", new { playbackPrefs = prefs }, user));
        Assert.Equal(HomeCarouselModes.Random, updated.HomeCarousel!.Mode);
        Assert.Equal([b.Id, a.Id], updated.HomeCarousel.LibraryIds);
        Assert.Equal([b.Id, a.Id], (await MeAsync(host, user)).HomeCarousel!.LibraryIds);

        var withoutIds = await PutAsync(host, new { mode = "newest" }, user);
        Assert.Equal(HomeCarouselModes.Newest, withoutIds.Mode);
        Assert.Empty(withoutIds.LibraryIds);
        await using var db = await host.ContextAsync();
        var row = await db.Users.AsNoTracking().SingleAsync(u => u.Id == user, Ct);
        Assert.False(row.HomeCarouselRandom);
        Assert.Empty(row.HomeCarouselLibraryIds);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_admin_lists_carry_no_choice(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        await PutAsync(host, new { mode = "random" }, user);

        Assert.Null((await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Get, $"/users/{user}"))).HomeCarousel);
        var list = await host.ReadAsync<List<UserView>>(await host.SendAsync(HttpMethod.Get, "/users"));
        Assert.Contains(list, u => u.Id == user);
        Assert.All(list, u => Assert.Null(u.HomeCarousel));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Fifty_libraries_fit_and_fifty_one_are_400(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        List<Guid> ids;
        await using (var db = await host.ContextAsync())
        {
            var libraries = Enumerable.Range(0, User.MaxHomeCarouselLibraries + 1)
                .Select(n => new Library { Name = $"L{n:00}", Type = LibraryTypeNames.Movies, CreatedAt = DateTimeOffset.UtcNow }).ToList();
            db.Libraries.AddRange(libraries);
            await db.SaveChangesAsync(Ct);
            ids = [.. libraries.Select(l => l.Id)];
        }

        Assert.Equal(ids[..50], (await PutAsync(host, new { mode = "random", libraryIds = ids[..50] })).LibraryIds);
        Assert.Equal(ids[..50], (await MeAsync(host)).HomeCarousel!.LibraryIds);

        using var tooMany = await host.SendAsync(HttpMethod.Put, Path, new { mode = "random", libraryIds = ids });
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Equal("request.invalid", await ItemHost.CodeAsync(tooMany));
        Assert.Equal(ids[..50], (await MeAsync(host)).HomeCarousel!.LibraryIds);
    }

    public static TheoryData<DatabaseKind, string> InvalidBodies()
    {
        string[] bodies = ["""{"mode":"shuffle"}""", """{"libraryIds":[]}""", """{"mode":null}""", "{}", "", "invisible", "clips"];
        var data = new TheoryData<DatabaseKind, string>();
        foreach (var kind in new[] { DatabaseKind.Postgres, DatabaseKind.Sqlite })
        {
            foreach (var body in bodies)
                data.Add(kind, body);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(InvalidBodies))]
    public async Task An_invalid_choice_is_400_keeps_the_stored_one_and_publishes_nothing(DatabaseKind kind, string body)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var visible = await host.CreateLibraryAsync("Visible", ItemHost.Movies, host.Folder("visible"));
        var invisible = await host.CreateLibraryAsync("Invisible", ItemHost.Movies, host.Folder("invisible"));
        var clips = await host.CreateLibraryAsync("Clips", LibraryTypeNames.Clips, host.Folder("clips"), new { defaultAgeRating = 0 });
        var user = await BrowseSeed.UserAsync(host, visible.Id, clips.Id);
        await PutAsync(host, new { mode = "random", libraryIds = new[] { visible.Id } }, user);
        using var reader = await EventsAsync(host, user);
        var json = body switch
        {
            "invisible" => JsonSerializer.Serialize(new { mode = "random", libraryIds = new[] { visible.Id, invisible.Id } }),
            "clips" => JsonSerializer.Serialize(new { mode = "random", libraryIds = new[] { clips.Id } }),
            "" => null,
            _ => body,
        };

        using var response = await SendRawAsync(host, HttpMethod.Put, Path, user, json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("request.invalid", await ItemHost.CodeAsync(response));
        var stored = (await MeAsync(host, user)).HomeCarousel!;
        Assert.Equal(HomeCarouselModes.Random, stored.Mode);
        Assert.Equal([visible.Id], stored.LibraryIds);
        await PutAsync(host, new { mode = "newest" }, user);
        AssertChoice(HomeCarouselModes.Newest, [], await NextChoiceEventAsync(reader));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_malformed_library_id_or_seed_gets_the_framework_400(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();

        using var id = await SendRawAsync(host, HttpMethod.Put, Path, user, """{"mode":"random","libraryIds":["not-a-guid"]}""");
        Assert.Equal(HttpStatusCode.BadRequest, id.StatusCode);
        using var seed = await SendRawAsync(host, HttpMethod.Get, "/home?seed=abc", user, null);
        Assert.Equal(HttpStatusCode.BadRequest, seed.StatusCode);
        using var range = await SendRawAsync(host, HttpMethod.Get, "/home?seed=2147483648", user, null);
        Assert.Equal(HttpStatusCode.BadRequest, range.StatusCode);
        Assert.Equal(HomeCarouselModes.Newest, (await MeAsync(host, user)).HomeCarousel!.Mode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Libraries_that_are_deleting_or_no_longer_visible_are_hidden_but_kept(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var a = await host.CreateLibraryAsync("A", ItemHost.Movies, host.Folder("a"));
        var b = await host.CreateLibraryAsync("B", ItemHost.Movies, host.Folder("b"));
        var d = await host.CreateLibraryAsync("D", ItemHost.Movies, host.Folder("d"));
        var user = await BrowseSeed.UserAsync(host, a.Id, b.Id, d.Id);
        await PutAsync(host, new { mode = "random", libraryIds = new[] { a.Id, b.Id, d.Id } }, user);

        await using (var db = await host.ContextAsync())
            await db.Libraries.Where(l => l.Id == d.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.DeletingAt, DateTimeOffset.UtcNow), Ct);
        Assert.Equal([a.Id, b.Id], (await MeAsync(host, user)).HomeCarousel!.LibraryIds);

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { a.Id } })).StatusCode);
        Assert.Equal([a.Id], (await MeAsync(host, user)).HomeCarousel!.LibraryIds);
        await using (var db = await host.ContextAsync())
            Assert.Equal([a.Id, b.Id, d.Id], (await db.Users.AsNoTracking().SingleAsync(u => u.Id == user, Ct)).HomeCarouselLibraryIds);

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { a.Id, b.Id } })).StatusCode);
        Assert.Equal([a.Id, b.Id], (await MeAsync(host, user)).HomeCarousel!.LibraryIds);

        await using (var db = await host.ContextAsync())
            await db.Libraries.Where(l => l.Id == d.Id).ExecuteDeleteAsync(Ct);
        Assert.Equal([a.Id, b.Id], (await MeAsync(host, user)).HomeCarousel!.LibraryIds);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.SendAsync(HttpMethod.Put, Path, new { mode = "random", libraryIds = new[] { d.Id } }, user)).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_event_reaches_only_the_own_user(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("A", ItemHost.Movies, host.Folder("a"));
        var a = await BrowseSeed.UserAsync(host, library.Id);
        var b = await host.AddUserAsync();
        var admin = await host.AddUserAsync(UserRole.Admin);
        using var aEvents = await EventsAsync(host, a);
        using var bEvents = await EventsAsync(host, b);
        using var adminEvents = await EventsAsync(host, admin);

        await PutAsync(host, new { mode = "random", libraryIds = new[] { library.Id, library.Id } }, a);
        AssertChoice(HomeCarouselModes.Random, [library.Id], await NextChoiceEventAsync(aEvents));

        await PutAsync(host, new { mode = "newest" }, b);
        await PutAsync(host, new { mode = "random" }, admin);
        AssertChoice(HomeCarouselModes.Newest, [], await NextChoiceEventAsync(bEvents));
        AssertChoice(HomeCarouselModes.Random, [], await NextChoiceEventAsync(adminEvents));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Random_mode_picks_seeded_from_the_chosen_visible_library(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<IHomeSeedSource>(new FixedSeed(1234)));
        var a = await SeedLibraryAsync(host, "A");
        var b = await SeedLibraryAsync(host, "B");
        var hidden = await SeedLibraryAsync(host, "C");
        var user = await UserWithMaxAgeAsync(host, a.Id, b.Id);
        await PutAsync(host, new { mode = "random", libraryIds = new[] { a.Id } }, user);

        var seed42 = await RandomIdsAsync(host, user, 42);
        Assert.Equal(RandomPick.Take(a.Candidates, FeaturedHub.Limit, 42), seed42);
        Assert.Equal(seed42, await RandomIdsAsync(host, user, 42));
        var seed7 = await RandomIdsAsync(host, user, 7);
        Assert.Equal(RandomPick.Take(a.Candidates, FeaturedHub.Limit, 7), seed7);
        Assert.False(seed42.SequenceEqual(seed7));
        Assert.Equal(RandomPick.Take(a.Candidates, FeaturedHub.Limit, -7), await RandomIdsAsync(host, user, -7));

        // Across seeds the hub equals the pick over the candidates, while a pick that wrongly included the excluded
        // items, library B or the invisible library C would differ for some seed.
        var everything = a.Candidates.Concat(a.Excluded).Concat(b.Candidates).Concat(hidden.Candidates).ToArray();
        var differs = false;
        foreach (var seed in Enumerable.Range(1, 12))
        {
            var ids = await RandomIdsAsync(host, user, seed);
            Assert.Equal(RandomPick.Take(a.Candidates, FeaturedHub.Limit, seed), ids);
            Assert.Equal(ids.Length, ids.Distinct().Count());
            differs |= !RandomPick.Take(everything, FeaturedHub.Limit, seed).SequenceEqual(ids);
        }
        Assert.True(differs);

        var unseeded = await FeaturedAsync(host, user);
        Assert.Equal(RandomPick.Take(a.Candidates, FeaturedHub.Limit, 1234), unseeded!.Items.Select(i => i.Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Newest_mode_reports_its_mode_and_ignores_the_seed(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        await BrowseSeed.AddAsync(host, movies.Id, [.. Enumerable.Range(1, 8).Select(n => new SeedItem($"M{n}", AddedAt: BrowseSeed.Base.AddHours(n)))]);
        var user = await BrowseSeed.UserAsync(host, movies.Id);

        foreach (var query in new[] { "", "?seed=1", "?seed=-99" })
        {
            var hub = await FeaturedAsync(host, user, query);
            Assert.Equal(HomeCarouselModes.Newest, hub!.Mode);
            Assert.Equal(["M8", "M7", "M6", "M5", "M4"], hub.Items.Select(i => i.Title));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Random_mode_uses_the_server_default_set_unless_the_user_overrides_it(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var a = await SeedLibraryAsync(host, "A");
        var b = await SeedLibraryAsync(host, "B");
        var c = await SeedLibraryAsync(host, "C");
        var user = await UserWithMaxAgeAsync(host, a.Id, b.Id, c.Id);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", featuredLibraryIds = new[] { b.Id } })).StatusCode);

        await PutAsync(host, new { mode = "random" }, user);
        Assert.Equal(RandomPick.Take(b.Candidates, FeaturedHub.Limit, 5), await RandomIdsAsync(host, user, 5));

        await PutAsync(host, new { mode = "random", libraryIds = new[] { a.Id, c.Id } }, user);
        Assert.Equal(RandomPick.Take([.. a.Candidates, .. c.Candidates], FeaturedHub.Limit, 5), await RandomIdsAsync(host, user, 5));

        await PutAsync(host, new { mode = "random", libraryIds = new[] { c.Id } }, user);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { a.Id, b.Id } })).StatusCode);
        Assert.Equal(RandomPick.Take(b.Candidates, FeaturedHub.Limit, 5), await RandomIdsAsync(host, user, 5));

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", featuredLibraryIds = Array.Empty<Guid>() })).StatusCode);
        Assert.Equal(RandomPick.Take([.. a.Candidates, .. b.Candidates], FeaturedHub.Limit, 5), await RandomIdsAsync(host, user, 5));
    }
}
