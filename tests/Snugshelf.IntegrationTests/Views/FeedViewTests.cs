using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views.Golden;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Views.Kinds.Feeds;
using Snugshelf.Server.Views.Kinds.YouTube;

namespace Snugshelf.IntegrationTests.Views;

/// <summary>
/// The core feed view and the feed entry page (plan m8-ext-import-feeds T12, decisions 7, 14 and 19) with
/// <c>Fixtures.Full</c>: a <c>casts</c> library whose follows, entries and states are seeded rows (no fetch runs, the
/// clock stands still), the play targets from the fixture's store. Golden files in <c>Golden/Fixtures/Feeds/</c> for all
/// four catalogues; the play action, the reasons without a play target, the visibility rule and a YouTube library that
/// keeps its own view. Both providers.
/// </summary>
public sealed class FeedViewTests(PostgresFixture postgres)
{
    private const string Full = "org.example.full";

    private static readonly DateTimeOffset Start = new(2026, 12, 13, 20, 0, 0, TimeSpan.Zero);

    private static readonly Guid CastsId = new("00000000-0000-0000-0000-00000000f001");
    private static readonly Guid MorningId = new("00000000-0000-0000-0000-00000000f101");
    private static readonly Guid NightId = new("00000000-0000-0000-0000-00000000f102");
    private static readonly Guid EpisodeOneId = new("00000000-0000-0000-0000-00000000f201");
    private static readonly Guid EpisodeTwoId = new("00000000-0000-0000-0000-00000000f202");
    private static readonly Guid RetiredId = new("00000000-0000-0000-0000-00000000f203");
    private static readonly Guid NightOneId = new("00000000-0000-0000-0000-00000000f204");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string FixtureDirectory => Path.Combine(GoldenViewTests.FixtureDirectory, "Feeds");

    private sealed record Scene(ItemHost Host, ViewTestKit Kit, KitUser Jane, KitUser Admin, IReadOnlyDictionary<Guid, string> Names) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    /// <summary>
    /// Jane follows the feeds Morning cast (entries one, two and a retired one the source no longer lists) and Night cast
    /// (night one, which the source no longer plays) in the library Casts and has watched episode two; the admin follows
    /// Morning cast only when <paramref name="adminFollows"/>.
    /// </summary>
    private static async Task<Scene> StartAsync(DatabaseKind kind, PostgresFixture postgres, bool adminFollows = false)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        var time = new FakeTimeProvider(Start);
        var host = await AddonFixtures.StartAsync(db, s => s.AddSingleton<TimeProvider>(time), ("Library:FileWatcher", "false"));
        try
        {
            var jane = await host.AddUserAsync();
            await using (var context = await host.ContextAsync())
            {
                context.Libraries.Add(new Library { Id = CastsId, Name = "Casts", Type = "casts", CreatedAt = Start.AddDays(-30) });
                context.UserLibraryAccess.Add(new UserLibraryAccess { UserId = jane, LibraryId = CastsId });
                context.FeedSources.AddRange(
                    new FeedSource { Id = MorningId, AddonId = Full, ExternalId = "feed-1", Title = "Morning cast", ThumbnailUrl = "https://images.example.org/feeds/1.png" },
                    new FeedSource { Id = NightId, AddonId = Full, ExternalId = "feed-2", Title = "Night cast", ThumbnailUrl = "https://images.example.org/feeds/2.png" });
                context.FeedEntries.AddRange(
                    Entry(EpisodeOneId, MorningId, "feed-1.e1", "Episode 1", Start.AddDays(-1)),
                    Entry(EpisodeTwoId, MorningId, "feed-1.e2", "Episode 2", Start.AddHours(-2)),
                    Entry(RetiredId, MorningId, "feed-1.old", "Retired", Start.AddDays(-5), unavailable: true),
                    Entry(NightOneId, NightId, "feed-2.n1", "Night 1", Start.AddDays(-3)));
                context.FeedFollows.AddRange(
                    new FeedFollow { UserId = jane, LibraryId = CastsId, FeedSourceId = MorningId, CreatedAt = Start.AddDays(-10) },
                    new FeedFollow { UserId = jane, LibraryId = CastsId, FeedSourceId = NightId, CreatedAt = Start.AddDays(-10) });
                if (adminFollows)
                    context.FeedFollows.Add(new FeedFollow { UserId = host.AdminId, LibraryId = CastsId, FeedSourceId = MorningId, CreatedAt = Start.AddDays(-10) });
                context.FeedEntryStates.Add(new FeedEntryState
                {
                    UserId = jane, SourceKind = Full, ExternalId = "feed-1.e2", WatchedAt = Start.AddHours(-1), PositionSeconds = 120, UpdatedAt = Start.AddHours(-1),
                });
                await context.SaveChangesAsync(Ct);
            }
            await StoreAsync(host, 1, new { title = "Morning cast", entries = new[] { StoreEntry("e1", "Episode 1", Start.AddDays(-1)), StoreEntry("e2", "Episode 2", Start.AddHours(-2)) } });
            await StoreAsync(host, 2, new { title = "Night cast", entries = Array.Empty<object>() });
            var kit = await ViewTestKit.CreateAsync(host.Host, host.Client, TestAuth.Admin(host.AdminId));
            var names = new Dictionary<Guid, string>
            {
                [CastsId] = "lib-casts", [MorningId] = "source-morning", [NightId] = "source-night", [EpisodeOneId] = "entry-one",
                [EpisodeTwoId] = "entry-two", [RetiredId] = "entry-retired", [NightOneId] = "entry-night", [jane] = "jane", [host.AdminId] = "admin",
            };
            return new Scene(host, kit, new KitUser(jane, Admin: false), new KitUser(host.AdminId, Admin: true), names);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static FeedEntry Entry(Guid id, Guid source, string externalId, string title, DateTimeOffset published, bool unavailable = false) =>
        new()
        {
            Id = id, FeedSourceId = source, ExternalId = externalId, Title = title, PublishedAt = published,
            ThumbnailUrl = $"https://images.example.org/entries/{externalId}.png", FetchedAt = Start.AddDays(-1), UnavailableAt = unavailable ? Start.AddDays(-1) : null,
        };

    private static object StoreEntry(string entryId, string title, DateTimeOffset published) => new { entryId, title, publishedAt = published };

    private static async Task StoreAsync(ItemHost host, int feed, object body)
    {
        var response = await host.FullAsync(HttpMethod.Put, $"feeds/{feed}", body);
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    private static async Task ModesAsync(ItemHost host, object modes)
    {
        var response = await host.FullAsync(HttpMethod.Put, "state", new { modes });
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    private static List<string> Ids(JsonObject document) => [.. document["sections"]!.AsArray().Select(s => s!["id"]!.GetValue<string>())];

    private static JsonObject Section(JsonObject document, string id) =>
        document["sections"]!.AsArray().Single(s => s!["id"]!.GetValue<string>() == id)!.AsObject();

    private static List<JsonObject> Buttons(JsonObject document) =>
        [.. Section(document, FeedEntryViewRoute.ActionsSection)["block"]!["children"]!.AsArray().Select(b => b!.AsObject())];

    private static string? EmptyText(JsonObject document, string section) =>
        Section(document, section)["block"]!["props"]!["text"]?.GetValue<string>();

    private static async Task<(HttpStatusCode Status, string? Code)> ViewProblemAsync(Scene scene, string route, KitUser user)
    {
        using var response = await scene.Kit.SendAsync(route, KitCatalogue.Full, user.Auth);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text)?["code"]?.GetValue<string>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_feed_view_and_the_entry_page_resolve_to_their_committed_fixtures_in_every_catalogue(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);

        await GoldenViewTests.CompareAsync(scene.Kit, scene.Names, scene.Jane, scene.Admin,
        [
            ("library/{lib-casts}", false),
            ("library/{lib-casts}", true),
            ("feed-entry/{entry-one}", false),
            ("feed-entry/{entry-night}", false),
            ("feed-entry/{entry-retired}", false),
        ], FixtureDirectory, kind);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_casts_library_answers_the_feed_view_whose_cards_open_the_entry_page_and_toggle_watched(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);

        var document = await scene.Kit.GetAsync($"library/{CastsId}", KitCatalogue.Full, scene.Jane, "en");
        var follows = Section(document, FeedLibraryViewBuilder.FollowsSection)["data"]!["items"]!.AsArray();
        var entries = Section(document, FeedLibraryViewBuilder.EntriesSection)["data"]!["items"]!.AsArray();
        var watchedUrl = entries[1]!["view"]!["actions"]!["watched"]!["url"]!.GetValue<string>();
        var toggled = await scene.Host.SendAsync(HttpMethod.Put, watchedUrl["/api/v1".Length..],
            entries[1]!["view"]!["actions"]!["watched"]!["body"]!.DeepClone(), scene.Jane.Id);
        await using var context = await scene.Host.ContextAsync();
        var state = await context.FeedEntryStates.AsNoTracking().SingleAsync(s => s.UserId == scene.Jane.Id && s.ExternalId == "feed-1.e1", Ct);

        Assert.Equal([FeedLibraryViewBuilder.FollowsSection, FeedLibraryViewBuilder.EntriesSection], Ids(document));
        Assert.Equal(["Morning cast", "Night cast"], follows.Select(f => f!["title"]!.GetValue<string>()));
        Assert.Equal("https://images.example.org/feeds/1.png", follows[0]!["view"]!["poster"]!.GetValue<string>());
        Assert.Equal([$"feed-entry/{EpisodeTwoId}", $"feed-entry/{EpisodeOneId}", $"feed-entry/{NightOneId}"],
            entries.Select(e => e!["view"]!["route"]!.GetValue<string>()));
        Assert.Equal([true, false, false], entries.Select(e => e!["watched"]!.GetValue<bool>()));
        Assert.Equal("Morning cast · 2 hours ago", entries[0]!["labels"]!["subtitle"]!.GetValue<string>());
        Assert.Equal($"/api/v1/feeds/entries/{EpisodeOneId}/state", watchedUrl);
        Assert.False(entries[1]!["view"]!["actions"]!["unwatched"]!["body"]!["watched"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.OK, toggled.StatusCode);
        Assert.Equal(Start, state.WatchedAt);
        Assert.Equal((HttpStatusCode.NotFound, "view.not_found"), await ViewProblemAsync(scene, $"library/{CastsId}/shelf", scene.Jane));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_entry_page_carries_the_play_engine_action_the_source_names_and_drops_it_for_a_client_without_the_engine(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        var route = $"feed-entry/{EpisodeOneId}";

        var full = await scene.Kit.GetAsync(route, KitCatalogue.Full, scene.Jane, "en");
        var primitive = await scene.Kit.GetAsync(route, KitCatalogue.Primitive, scene.Jane, "en");
        var header = await scene.Kit.GetAsync(route, KitCatalogue.Full, scene.Jane, "en", FeedEntryViewRoute.HeaderSection);
        var play = Buttons(full)[0]["action"]!;

        Assert.Equal([FeedEntryViewRoute.HeaderSection, FeedEntryViewRoute.ActionsSection], Ids(full));
        Assert.Equal("Episode 1", full["title"]!.GetValue<string>());
        Assert.Equal(("engine", "audio-player", "https://media.example.org/fullfeed/1/e1.mp3"),
            (play["type"]!.GetValue<string>(), play["engine"]!.GetValue<string>(), play["params"]!["url"]!.GetValue<string>()));
        Assert.Equal(["Play", "Watched"], Buttons(full).Select(b => b["props"]!["label"]!.GetValue<string>()));
        Assert.DoesNotContain("\"engine\"", primitive.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(("Morning cast", "Episode 1"),
            (header["data"]!["item"]!["sourceTitle"]!.GetValue<string>(), header["data"]!["item"]!["title"]!.GetValue<string>()));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_a_play_target_the_entry_page_shows_the_reason_instead_of_the_play_action(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres, adminFollows: true);
        var route = $"feed-entry/{EpisodeOneId}";

        var gone = await scene.Kit.GetAsync($"feed-entry/{NightOneId}", KitCatalogue.Full, scene.Jane, "en");
        await ModesAsync(scene.Host, new Dictionary<string, string> { ["fullfeed.play"] = "throw" });
        var failed = await scene.Kit.GetAsync(route, KitCatalogue.Full, scene.Jane, "en");
        await ModesAsync(scene.Host, new Dictionary<string, string>());
        var disabled = await scene.Host.SendAsync(HttpMethod.Put, $"/addons/{Full}/enabled", new { enabled = false });
        var unavailable = await scene.Kit.GetAsync(route, KitCatalogue.Full, scene.Admin, "en");
        var state = await scene.Host.SendAsync(HttpMethod.Put, $"/feeds/entries/{EpisodeOneId}/state", new { watched = true });

        Assert.Equal("This entry can no longer be played.", EmptyText(gone, FeedEntryViewRoute.UnplayableSection));
        Assert.Equal("The source of this feed did not answer. Try again later.", EmptyText(failed, FeedEntryViewRoute.UnplayableSection));
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        Assert.Equal("The source of this feed is not available right now.", EmptyText(unavailable, FeedEntryViewRoute.UnplayableSection));
        Assert.Equal([FeedEntryViewRoute.HeaderSection, FeedEntryViewRoute.ActionsSection, FeedEntryViewRoute.UnplayableSection], Ids(unavailable));
        Assert.Equal(["Watched"], Buttons(unavailable).Select(b => b["props"]!["label"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.OK, state.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_entry_whose_source_the_caller_does_not_follow_or_an_unknown_entry_is_not_found(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        var bob = await scene.Host.AddUserAsync();
        await using (var context = await scene.Host.ContextAsync())
        {
            context.UserLibraryAccess.Add(new UserLibraryAccess { UserId = bob, LibraryId = CastsId });
            await context.SaveChangesAsync(Ct);
        }

        var notFollowed = await ViewProblemAsync(scene, $"feed-entry/{EpisodeOneId}", new KitUser(bob, Admin: false));
        var unknown = await ViewProblemAsync(scene, $"feed-entry/{Guid.NewGuid()}", scene.Jane);
        var bobsLibrary = await scene.Kit.GetAsync($"library/{CastsId}", KitCatalogue.Full, new KitUser(bob, Admin: false), "en");

        Assert.Equal((HttpStatusCode.NotFound, "view.not_found"), notFollowed);
        Assert.Equal((HttpStatusCode.NotFound, "view.not_found"), unknown);
        Assert.Equal([FeedLibraryViewBuilder.EmptySection], Ids(bobsLibrary));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_youtube_library_keeps_its_own_view_next_to_a_feed_source(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        var youtube = Guid.CreateVersion7();
        await using (var context = await scene.Host.ContextAsync())
        {
            context.Libraries.Add(new Library { Id = youtube, Name = "YouTube", Type = LibraryTypeNames.YouTube, CreatedAt = Start });
            await context.SaveChangesAsync(Ct);
        }

        var document = await scene.Kit.GetAsync($"library/{youtube}", KitCatalogue.Full, scene.Admin, "en");

        Assert.Equal([YouTubeLibraryViewBuilder.LinkSection], Ids(document));
    }
}
