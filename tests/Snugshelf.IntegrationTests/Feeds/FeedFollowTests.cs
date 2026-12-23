using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.Integrations.Feeds.Follows;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Libraries;

namespace Snugshelf.IntegrationTests.Feeds;

/// <summary>
/// Feed follows, entries, states and play targets (decision 14, API part) against <see cref="FollowCaseAddon"/>, a throwaway
/// addon feed source serving the test built-in type <c>radio</c>, installed under one or two ids. Entries are seeded rows
/// (the fetch job is not part of this). Both providers.
/// </summary>
public sealed class FeedFollowTests(PostgresFixture postgres)
{
    private const string A = "org.example.follow-a";
    private const string B = "org.example.follow-b";

    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task InstallAsync(TestDatabase db, string addonId, string finds)
    {
        var folder = AddonFixtures.Folder(db, new AddonFixture(AppContext.BaseDirectory, addonId, "1.0.0"));
        Directory.CreateDirectory(Path.Combine(folder, "translations"));
        File.Copy(typeof(FeedFollowTests).Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
        await File.WriteAllTextAsync(Path.Combine(folder, "translations", "en.json"), new JsonObject { ["feedSources.casts"] = "Casts" }.ToJsonString(), Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, FollowCaseAddon.FindsFile), finds, Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, FollowCaseAddon.ModeFile), FollowCaseModes.Ok, Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = addonId,
            ["version"] = "1.0.0",
            ["contract"] = ">=1.6 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = typeof(FollowCaseAddon).FullName },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "Follow case" },
            ["contributes"] = new JsonObject
            {
                ["feedSources"] = new JsonArray("casts"),
                ["engines"] = new JsonArray(Engines.AudioPlayer),
            },
        }.ToJsonString(), Ct);
        await AddonFixtures.AddStateAsync(db, addonId, "1.0.0");
    }

    private static string AddonFolder(ItemHost host, string addonId) =>
        AddonFixtures.Folder(host.Db, new AddonFixture(AppContext.BaseDirectory, addonId, "1.0.0"));

    private static Task SetModeAsync(ItemHost host, string addonId, string mode) =>
        File.WriteAllTextAsync(Path.Combine(AddonFolder(host, addonId), FollowCaseAddon.ModeFile), mode, Ct);

    /// <summary>A host with <see cref="A"/> (finds <c>feed:</c>) and, when asked, <see cref="B"/> (finds <c>feed:</c> and <c>b:</c>).</summary>
    private static async Task<ItemHost> StartAsync(DatabaseKind kind, PostgresFixture postgres, bool withB = false, Action<IServiceCollection>? services = null)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await InstallAsync(db, A, "feed:");
        if (withB)
            await InstallAsync(db, B, "feed:,b:");
        return await AddonFixtures.StartAsync(db, s =>
        {
            s.AddSingleton<IBuiltInLibraryTypes>(new RadioBuiltIns());
            services?.Invoke(s);
        });
    }

    private static async Task<Guid> RadioAsync(ItemHost host, string name)
    {
        var response = await host.SendAsync(HttpMethod.Post, "/libraries", new { name, type = "radio", folders = new[] { host.Folder(name) } });
        return (await host.ReadAsync<LibraryView>(response, HttpStatusCode.Created)).Id;
    }

    private static async Task<Guid> UserAsync(ItemHost host, params Guid[] libraries)
    {
        var user = await host.AddUserAsync();
        await using var context = await host.ContextAsync();
        context.UserLibraryAccess.AddRange(libraries.Select(l => new UserLibraryAccess { UserId = user, LibraryId = l }));
        await context.SaveChangesAsync(Ct);
        return user;
    }

    private static Task<HttpResponseMessage> FollowAsync(ItemHost host, Guid library, Guid? user, object? body) =>
        host.SendAsync(HttpMethod.Post, $"/libraries/{library}/feeds", body, user);

    private static async Task<FeedFollowView> FollowedAsync(ItemHost host, Guid library, Guid? user, string input, string? source = null,
        HttpStatusCode expected = HttpStatusCode.Created) =>
        await host.ReadAsync<FeedFollowView>(await FollowAsync(host, library, user, new { input, source }), expected);

    private static async Task<(HttpStatusCode Status, string Code, string? AddonCode, string? Detail)> ProblemAsync(Task<HttpResponseMessage> request)
    {
        var response = await request;
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        string? Read(string name) => body.RootElement.TryGetProperty(name, out var value) ? value.GetString() : null;
        return (response.StatusCode, body.RootElement.GetProperty("code").GetString()!, Read(FeedErrors.AddonCodeExtension), Read("detail"));
    }

    private static async Task<List<FeedEntry>> SeedEntriesAsync(ItemHost host, Guid sourceId, params (string ExternalId, DateTimeOffset PublishedAt, bool Unavailable)[] entries)
    {
        await using var context = await host.ContextAsync();
        var rows = entries.Select(e => new FeedEntry
        {
            FeedSourceId = sourceId, ExternalId = e.ExternalId, Title = "Title " + e.ExternalId, PublishedAt = e.PublishedAt,
            ThumbnailUrl = $"https://images.example.org/{e.ExternalId}.png", FetchedAt = T0, UnavailableAt = e.Unavailable ? T0 : null,
        }).ToList();
        context.FeedEntries.AddRange(rows);
        await context.SaveChangesAsync(Ct);
        return rows;
    }

    private static async Task<HttpStatusCode> DisableAsync(ItemHost host, string addonId) =>
        (await host.SendAsync(HttpMethod.Put, $"/addons/{addonId}/enabled", new { enabled = false })).StatusCode;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Following_creates_the_source_and_one_fetch_job_and_a_repeat_answers_200(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var library = await RadioAsync(host, "Casts");
        var other = await RadioAsync(host, "More casts");
        var user = await UserAsync(host, library, other);
        var second = await UserAsync(host, library);

        var created = await FollowedAsync(host, library, user, "feed:7");
        var again = await FollowedAsync(host, library, user, "feed:7", expected: HttpStatusCode.OK);
        var elsewhere = await FollowedAsync(host, other, user, "feed:7");
        var shared = await FollowedAsync(host, library, second, "feed:7");
        var listed = await host.ReadAsync<FeedFollowList>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library}/feeds", userId: user));
        var adminList = await host.ReadAsync<FeedFollowList>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library}/feeds"));

        await using var context = await host.ContextAsync();
        var source = await context.FeedSources.AsNoTracking().SingleAsync(Ct);
        var follow = await context.FeedFollows.AsNoTracking().SingleAsync(f => f.Id == created.Id, Ct);
        var jobs = await context.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.FeedFetch).ToListAsync(Ct);
        // LastFetchedAt is left out: the enqueued fetch job may already have run (FeedFetchTests covers it).
        Assert.Equal((A, "feed-7", "Feed 7", "https://images.example.org/7.png", 0),
            (source.AddonId, source.ExternalId, source.Title, source.ThumbnailUrl, source.FailedRuns));
        Assert.Equal(new FeedFollowView(follow.Id, library, source.Id, A, "Feed 7", "https://images.example.org/7.png", true, follow.CreatedAt), created);
        Assert.Equal((user, library, source.Id), (follow.UserId, follow.LibraryId, follow.FeedSourceId));
        Assert.Equal(created, again);
        Assert.Equal((other, source.Id), (elsewhere.LibraryId, elsewhere.FeedSourceId));
        Assert.NotEqual(created.Id, elsewhere.Id);
        Assert.Equal(source.Id, shared.FeedSourceId);
        var job = Assert.Single(jobs);
        Assert.Equal((JobTargetTypes.FeedSource, (Guid?)source.Id), (job.TargetType, job.TargetId));
        Assert.Equal([created], listed.Items);
        Assert.Empty(adminList.Items);
        Assert.Equal($"feed:7|{second}|en", await File.ReadAllTextAsync(Path.Combine(AddonFolder(host, A), FollowCaseAddon.LastQueryFile), Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_input_rule_and_each_source_answer_map_to_their_codes(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var library = await RadioAsync(host, "Casts");
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var user = await UserAsync(host, library, movies.Id);

        Assert.Equal((HttpStatusCode.BadRequest, FeedErrors.InputInvalid),
            Short(await ProblemAsync(FollowAsync(host, library, user, new { input = new string('x', FeedFollowService.MaxInputLength + 1) }))));
        Assert.Equal((HttpStatusCode.NotFound, FeedErrors.NotFound),
            Short(await ProblemAsync(FollowAsync(host, library, user, new { input = new string('x', FeedFollowService.MaxInputLength) }))));
        Assert.Equal((HttpStatusCode.BadRequest, FeedErrors.InputInvalid), Short(await ProblemAsync(FollowAsync(host, library, user, new { input = "" }))));
        Assert.Equal((HttpStatusCode.BadRequest, FeedErrors.InputInvalid), Short(await ProblemAsync(FollowAsync(host, library, user, new { input = "feed:\u00011" }))));
        Assert.Equal((HttpStatusCode.BadRequest, FeedErrors.InputInvalid), Short(await ProblemAsync(FollowAsync(host, library, user, null))));
        Assert.Equal((HttpStatusCode.BadRequest, FeedErrors.InputInvalid, A + ".bad-input", "The feed source cannot use this input. Check the address and try again."),
            await ProblemAsync(FollowAsync(host, library, user, new { input = "bad" })));
        Assert.Equal((HttpStatusCode.BadGateway, FeedErrors.SourceFailed), Short(await ProblemAsync(FollowAsync(host, library, user, new { input = "badcode" }))));
        Assert.Equal((HttpStatusCode.NotFound, FeedErrors.NotFound), Short(await ProblemAsync(FollowAsync(host, library, user, new { input = "unknown" }))));
        Assert.Equal((HttpStatusCode.Conflict, FeedErrors.FeatureUnavailable),
            Short(await ProblemAsync(FollowAsync(host, library, user, new { input = "feed:1", source = "org.example.none" }))));
        Assert.Equal((HttpStatusCode.Conflict, FeedErrors.FeatureUnavailable),
            Short(await ProblemAsync(FollowAsync(host, movies.Id, user, new { input = "feed:1" }))));
        await SetModeAsync(host, A, FollowCaseModes.Throw);
        Assert.Equal((HttpStatusCode.BadGateway, FeedErrors.SourceFailed), Short(await ProblemAsync(FollowAsync(host, library, user, new { input = "feed:1" }))));

        await using var context = await host.ContextAsync();
        Assert.Equal((0, 0), (await context.FeedSources.CountAsync(Ct), await context.FeedFollows.CountAsync(Ct)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_first_available_source_that_finds_the_feed_wins(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres, withB: true);
        var library = await RadioAsync(host, "Casts");
        var user = await UserAsync(host, library);

        var onlyB = await FollowedAsync(host, library, user, "b:1");
        var both = await FollowedAsync(host, library, user, "feed:1");
        var asked = await FollowedAsync(host, library, user, "feed:2", source: B);
        await SetModeAsync(host, A, FollowCaseModes.Throw);
        var pastFailure = await FollowedAsync(host, library, user, "b:3");
        var failedAndMissing = Short(await ProblemAsync(FollowAsync(host, library, user, new { input = "b-none" })));
        await SetModeAsync(host, A, FollowCaseModes.Ok);
        Assert.Equal(HttpStatusCode.OK, await DisableAsync(host, A));
        var disabledA = await FollowedAsync(host, library, user, "feed:4");
        var listed = await host.ReadAsync<FeedFollowList>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library}/feeds", userId: user));

        Assert.Equal([B, A, B, B, B], new[] { onlyB, both, asked, pastFailure, disabledA }.Select(f => f.AddonId));
        Assert.Equal((HttpStatusCode.BadGateway, FeedErrors.SourceFailed), failedAndMissing);
        Assert.Equal(
            [("Feed 1", A, false), ("Feed 2", B, true), ("Feed 4", B, true), ("Feed b:1", B, true), ("Feed b:3", B, true)],
            listed.Items.Select(f => (f.Title, f.AddonId, f.Available)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Entries_come_newest_first_in_pages_of_50_with_the_callers_state(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var library = await RadioAsync(host, "Casts");
        var user = await UserAsync(host, library);
        var follow = await FollowedAsync(host, library, user, "feed:1");
        var seeds = Enumerable.Range(0, 53).Select(i => ($"feed-1.e{i}", T0.AddMinutes(i), false))
            .Append(("feed-1.tie", T0.AddMinutes(10), false))
            .Append(("feed-1.gone1", T0.AddDays(1), true))
            .Append(("feed-1.gone2", T0.AddDays(2), true))
            .ToArray();
        var entries = await SeedEntriesAsync(host, follow.FeedSourceId, seeds);
        await using (var context = await host.ContextAsync())
        {
            var unfollowed = new FeedSource { AddonId = A, ExternalId = "feed-9", Title = "Feed 9" };
            context.FeedSources.Add(unfollowed);
            await context.SaveChangesAsync(Ct);
            await SeedEntriesAsync(host, unfollowed.Id, ("feed-9.e1", T0.AddDays(3), false));
        }
        var newest = entries.Single(e => e.ExternalId == "feed-1.e52");
        var gone = entries.Single(e => e.ExternalId == "feed-1.gone1");

        var watched = await host.ReadAsync<FeedEntryStateView>(await host.SendAsync(HttpMethod.Put, $"/feeds/entries/{newest.Id}/state", new { watched = true }, user));
        var positioned = await host.ReadAsync<FeedEntryStateView>(
            await host.SendAsync(HttpMethod.Put, $"/feeds/entries/{newest.Id}/state", new { positionSeconds = FeedFollowService.MaxPositionSeconds }, user));
        var first = await host.ReadAsync<FeedEntryPage>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library}/feeds/entries", userId: user));
        var second = await host.ReadAsync<FeedEntryPage>(
            await host.SendAsync(HttpMethod.Get, $"/libraries/{library}/feeds/entries?cursor={first.NextCursor}", userId: user));
        var cleared = await host.ReadAsync<FeedEntryStateView>(await host.SendAsync(HttpMethod.Put, $"/feeds/entries/{newest.Id}/state", new { watched = false }, user));
        var onGone = await host.ReadAsync<FeedEntryStateView>(await host.SendAsync(HttpMethod.Put, $"/feeds/entries/{gone.Id}/state", new { positionSeconds = 0 }, user));

        Assert.Equal(new FeedEntryStateView(newest.Id, true, null), watched);
        Assert.Equal(new FeedEntryStateView(newest.Id, true, FeedFollowService.MaxPositionSeconds), positioned);
        Assert.Equal(new FeedEntryStateView(newest.Id, false, FeedFollowService.MaxPositionSeconds), cleared);
        Assert.Equal(new FeedEntryStateView(gone.Id, false, 0), onGone);
        Assert.Equal((50, 4, (string?)null), (first.Items.Count, second.Items.Count, second.NextCursor));
        var all = first.Items.Concat(second.Items).ToList();
        Assert.Equal(
            entries.Where(e => e.UnavailableAt is null).Select(e => e.PublishedAt).OrderDescending(),
            all.Select(e => e.PublishedAt));
        Assert.Equal(entries.Where(e => e.UnavailableAt is null).Select(e => e.Id).Order(), all.Select(e => e.Id).Order());
        Assert.Equal(
            new FeedEntryView(newest.Id, follow.FeedSourceId, A, "Feed 1", "Title feed-1.e52", newest.PublishedAt, "https://images.example.org/feed-1.e52.png",
                true, true, FeedFollowService.MaxPositionSeconds),
            first.Items[0]);
        Assert.All(all.Skip(1), e => Assert.Equal((false, (int?)null), (e.Watched, e.PositionSeconds)));
        await using var check = await host.ContextAsync();
        Assert.Equal(
            [(A, "feed-1.e52", (int?)FeedFollowService.MaxPositionSeconds, false), (A, "feed-1.gone1", 0, false)],
            (await check.FeedEntryStates.AsNoTracking().Where(s => s.UserId == user).ToListAsync(Ct))
                .OrderBy(s => s.ExternalId, StringComparer.Ordinal).Select(s => (s.SourceKind, s.ExternalId, s.PositionSeconds, s.WatchedAt is not null)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task State_bounds_and_a_foreign_cursor_answer_400(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var library = await RadioAsync(host, "Casts");
        var user = await UserAsync(host, library);
        var follow = await FollowedAsync(host, library, user, "feed:1");
        var entry = (await SeedEntriesAsync(host, follow.FeedSourceId, ("feed-1.e1", T0, false)))[0];
        var url = $"/feeds/entries/{entry.Id}/state";

        Assert.Equal((HttpStatusCode.BadRequest, FeedErrors.RequestInvalid),
            Short(await ProblemAsync(host.SendAsync(HttpMethod.Put, url, new { positionSeconds = FeedFollowService.MaxPositionSeconds + 1 }, user))));
        Assert.Equal((HttpStatusCode.BadRequest, FeedErrors.RequestInvalid), Short(await ProblemAsync(host.SendAsync(HttpMethod.Put, url, new { positionSeconds = -1 }, user))));
        Assert.Equal((HttpStatusCode.BadRequest, FeedErrors.RequestInvalid), Short(await ProblemAsync(host.SendAsync(HttpMethod.Put, url, new { }, user))));
        Assert.Equal((HttpStatusCode.BadRequest, FeedErrors.RequestInvalid), Short(await ProblemAsync(host.SendAsync(HttpMethod.Put, url, null, user))));
        Assert.Equal((HttpStatusCode.BadRequest, FeedErrors.RequestInvalid),
            Short(await ProblemAsync(host.SendAsync(HttpMethod.Get, $"/libraries/{library}/feeds/entries?cursor=not-a-cursor", userId: user))));
        await using var context = await host.ContextAsync();
        Assert.Equal(0, await context.FeedEntryStates.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_play_target_answers_with_the_engine_or_its_code(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var library = await RadioAsync(host, "Casts");
        var user = await UserAsync(host, library);
        var follow = await FollowedAsync(host, library, user, "feed:1");
        var rows = await SeedEntriesAsync(host, follow.FeedSourceId, ("feed-1.e1", T0, false), ("gone", T0, false), ("feed-1.old", T0, true));
        Task<HttpResponseMessage> Play(FeedEntry entry) => host.SendAsync(HttpMethod.Get, $"/feeds/entries/{entry.Id}/play", userId: user);

        var target = await host.ReadAsync<FeedPlayTargetView>(await Play(rows[0]));
        var nullTarget = Short(await ProblemAsync(Play(rows[1])));
        var unavailable = Short(await ProblemAsync(Play(rows[2])));
        await SetModeAsync(host, A, FollowCaseModes.BadEngine);
        var badEngine = Short(await ProblemAsync(Play(rows[0])));
        await SetModeAsync(host, A, FollowCaseModes.Throw);
        var thrown = Short(await ProblemAsync(Play(rows[0])));
        await SetModeAsync(host, A, FollowCaseModes.Ok);
        Assert.Equal(HttpStatusCode.OK, await DisableAsync(host, A));
        var disabled = Short(await ProblemAsync(Play(rows[0])));
        var stateWhileDisabled = await host.SendAsync(HttpMethod.Put, $"/feeds/entries/{rows[0].Id}/state", new { watched = true }, user);
        var entriesWhileDisabled = await host.ReadAsync<FeedEntryPage>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library}/feeds/entries", userId: user));

        Assert.Equal((rows[0].Id, Engines.AudioPlayer, "https://media.example.org/feed-1/feed-1.e1.mp3"),
            (target.EntryId, target.Engine, target.Parameters.GetProperty("url").GetString()));
        Assert.Equal((HttpStatusCode.NotFound, FeedErrors.NotFound), nullTarget);
        Assert.Equal((HttpStatusCode.NotFound, FeedErrors.NotFound), unavailable);
        Assert.Equal((HttpStatusCode.BadGateway, FeedErrors.SourceFailed), badEngine);
        Assert.Equal((HttpStatusCode.BadGateway, FeedErrors.SourceFailed), thrown);
        Assert.Equal((HttpStatusCode.Conflict, FeedErrors.FeatureUnavailable), disabled);
        Assert.Equal(HttpStatusCode.OK, stateWhileDisabled.StatusCode);
        Assert.Equal([("feed-1.e1", true), ("gone", false)], entriesWhileDisabled.Items.Select(e => (e.Title[6..], e.Watched)).OrderBy(e => e.Item1, StringComparer.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Another_users_follow_and_an_invisible_library_answer_404(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var library = await RadioAsync(host, "Casts");
        var shared = await RadioAsync(host, "Shared casts");
        var owner = await UserAsync(host, library);
        var outsider = await UserAsync(host, shared);
        var neighbour = await UserAsync(host, library, shared);
        var follow = await FollowedAsync(host, library, owner, "feed:1");
        var entry = (await SeedEntriesAsync(host, follow.FeedSourceId, ("feed-1.e1", T0, false)))[0];
        await using (var context = await host.ContextAsync())
        {
            // A follow row in a library the outsider cannot see does not make the entry visible.
            context.FeedFollows.Add(new FeedFollow { UserId = outsider, LibraryId = library, FeedSourceId = follow.FeedSourceId, CreatedAt = T0 });
            await context.SaveChangesAsync(Ct);
        }
        var state = $"/feeds/entries/{entry.Id}/state";
        var play = $"/feeds/entries/{entry.Id}/play";

        Assert.Equal((HttpStatusCode.NotFound, FeedErrors.LibraryNotFound), Short(await ProblemAsync(host.SendAsync(HttpMethod.Get, $"/libraries/{library}/feeds", userId: outsider))));
        Assert.Equal((HttpStatusCode.NotFound, FeedErrors.LibraryNotFound), Short(await ProblemAsync(FollowAsync(host, library, outsider, new { input = "feed:2" }))));
        Assert.Equal((HttpStatusCode.NotFound, FeedErrors.LibraryNotFound),
            Short(await ProblemAsync(host.SendAsync(HttpMethod.Get, $"/libraries/{library}/feeds/entries", userId: outsider))));
        Assert.Equal((HttpStatusCode.NotFound, FeedErrors.LibraryNotFound),
            Short(await ProblemAsync(host.SendAsync(HttpMethod.Delete, $"/libraries/{library}/feeds/{follow.Id}", userId: outsider))));
        Assert.Equal((HttpStatusCode.NotFound, FeedErrors.NotFound), Short(await ProblemAsync(host.SendAsync(HttpMethod.Put, state, new { watched = true }, outsider))));
        Assert.Equal((HttpStatusCode.NotFound, FeedErrors.NotFound), Short(await ProblemAsync(host.SendAsync(HttpMethod.Get, play, userId: outsider))));
        Assert.Equal((HttpStatusCode.NotFound, FeedErrors.NotFound),
            Short(await ProblemAsync(host.SendAsync(HttpMethod.Delete, $"/libraries/{library}/feeds/{follow.Id}", userId: neighbour))));
        Assert.Equal((HttpStatusCode.NotFound, FeedErrors.NotFound), Short(await ProblemAsync(host.SendAsync(HttpMethod.Put, state, new { watched = true }, neighbour))));
        Assert.Equal((HttpStatusCode.NotFound, FeedErrors.NotFound), Short(await ProblemAsync(host.SendAsync(HttpMethod.Get, play, userId: neighbour))));
        Assert.Empty((await host.ReadAsync<FeedEntryPage>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library}/feeds/entries", userId: neighbour))).Items);
        Assert.Equal((HttpStatusCode.NotFound, FeedErrors.LibraryNotFound),
            Short(await ProblemAsync(host.SendAsync(HttpMethod.Get, $"/libraries/{Guid.CreateVersion7()}/feeds", userId: owner))));

        await FollowedAsync(host, shared, neighbour, "feed:1");
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, state, new { watched = true }, neighbour)).StatusCode);
        var adminFollow = await FollowedAsync(host, library, null, "feed:1");
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Get, play)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/libraries/{library}/feeds/{follow.Id}", userId: owner)).StatusCode);
        Assert.Equal((HttpStatusCode.NotFound, FeedErrors.NotFound),
            Short(await ProblemAsync(host.SendAsync(HttpMethod.Delete, $"/libraries/{library}/feeds/{follow.Id}", userId: owner))));
        Assert.Equal((HttpStatusCode.NotFound, FeedErrors.NotFound), Short(await ProblemAsync(host.SendAsync(HttpMethod.Get, play, userId: owner))));
        await using var check = await host.ContextAsync();
        Assert.Equal([adminFollow.Id], await check.FeedFollows.AsNoTracking().Where(f => f.UserId == host.AdminId).Select(f => f.Id).ToListAsync(Ct));
        Assert.Equal(1, await check.FeedEntries.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_source_removed_between_its_lookup_and_the_follow_insert_is_created_again_by_the_retry(DatabaseKind kind)
    {
        RemovingSourceBeforeFollowSave? removal = null;
        await using var host = await StartAsync(kind, postgres, services: s => s.AddSingleton<IDbContextFactory<SnugshelfDbContext>>(sp =>
            removal = new RemovingSourceBeforeFollowSave(new SnugshelfDbContextFactory(sp.GetRequiredService<IDatabaseProvider>(),
                sp.GetRequiredService<ILoggerFactory>(), b => b.AddInterceptors(new ForbiddenSqlGuard()), sp.GetRequiredService<TimeProvider>()))));
        var library = await RadioAsync(host, "Casts");
        var user = await UserAsync(host, library);
        var stale = new FeedSource { AddonId = A, ExternalId = "feed-7", Title = "Feed 7", ThumbnailUrl = "https://images.example.org/7.png", LastFetchedAt = T0 };
        await using (var seed = await host.ContextAsync())
        {
            seed.FeedSources.Add(stale);
            await seed.SaveChangesAsync(Ct);
        }
        await SeedEntriesAsync(host, stale.Id, ("feed-7.a", T0, false));

        var followed = await FollowedAsync(host, library, user, "feed:7");

        await using var check = await host.ContextAsync();
        var source = await check.FeedSources.AsNoTracking().SingleAsync(Ct);
        var follow = await check.FeedFollows.AsNoTracking().SingleAsync(Ct);
        var jobs = await check.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.FeedFetch).Select(j => j.TargetId).ToListAsync(Ct);
        Assert.Equal(1, removal!.Removed);
        Assert.NotEqual(stale.Id, source.Id);
        Assert.Equal((A, "feed-7", "Feed 7"), (source.AddonId, source.ExternalId, source.Title));
        Assert.Equal(new FeedFollowView(follow.Id, library, source.Id, A, "Feed 7", "https://images.example.org/7.png", true, follow.CreatedAt), followed);
        Assert.Equal((user, library, source.Id), (follow.UserId, follow.LibraryId, follow.FeedSourceId));
        Assert.Equal([(Guid?)source.Id], jobs);
        Assert.Equal(0, await check.FeedEntries.CountAsync(Ct));
    }

    private static (HttpStatusCode, string) Short((HttpStatusCode Status, string Code, string? AddonCode, string? Detail) problem) => (problem.Status, problem.Code);

    /// <summary>
    /// Deletes the stored source once, on another connection, right before the first save that adds a follow to a source
    /// the context loaded: retention running between the follow's lookup and its insert.
    /// </summary>
    private sealed class RemovingSourceBeforeFollowSave(IDbContextFactory<SnugshelfDbContext> inner) : IDbContextFactory<SnugshelfDbContext>
    {
        private int _removed;

        public int Removed => Volatile.Read(ref _removed);

        public SnugshelfDbContext CreateDbContext()
        {
            var db = inner.CreateDbContext();
            db.SavingChanges += (_, _) =>
            {
                var added = db.ChangeTracker.Entries<FeedFollow>().Where(e => e.State == EntityState.Added).Select(e => e.Entity.FeedSourceId).ToList();
                var loaded = db.ChangeTracker.Entries<FeedSource>().Where(e => e.State != EntityState.Added && added.Contains(e.Entity.Id))
                    .Select(e => e.Entity.Id).ToList();
                if (loaded.Count == 0 || Interlocked.Exchange(ref _removed, 1) == 1)
                    return;
                using var other = inner.CreateDbContext();
                other.FeedSources.Where(s => loaded.Contains(s.Id)).ExecuteDelete();
            };
            return db;
        }
    }
}

/// <summary>
/// <see cref="Ok"/>: inputs starting with a prefix of <c>finds.txt</c> resolve to <c>feed-&lt;rest&gt;</c> titled
/// <c>Feed &lt;rest&gt;</c>, <c>bad</c> is invalid (<c>bad-input</c>), <c>badcode</c> invalid with a code off the pattern, anything
/// else not found; play targets name <c>audio-player</c> with a URL, the entry <c>gone</c> none. <see cref="Throw"/>: every call
/// throws. <see cref="BadEngine"/>: play targets name an engine the manifest does not list.
/// </summary>
public static class FollowCaseModes
{
    public const string Ok = "ok";
    public const string Throw = "throw";
    public const string BadEngine = "badEngine";
}

/// <summary>A throwaway addon with the feed source <c>casts</c> for the test built-in <c>radio</c>, configured by files in its folder.</summary>
public sealed class FollowCaseAddon : IAddon
{
    public const string FindsFile = "finds.txt";

    public const string ModeFile = "mode.txt";

    public const string LastQueryFile = "last-query.txt";

    public void Configure(IAddonBuilder builder)
    {
        builder.Services.AddSingleton(new FollowCaseFolder(builder.Context.Folder));
        builder.AddFeedSource<FollowCaseSource>("casts");
    }
}

public sealed record FollowCaseFolder(string Path)
{
    public string Read(string file) => File.ReadAllText(System.IO.Path.Combine(Path, file)).Trim();
}

public sealed class FollowCaseSource(FollowCaseFolder folder) : IFeedSource
{
    public IReadOnlyList<string> LibraryTypes { get; } = ["radio"];

    public async Task<FeedResolution> ResolveAsync(FeedResolveQuery query, CancellationToken cancellationToken)
    {
        await File.WriteAllTextAsync(Path.Combine(folder.Path, FollowCaseAddon.LastQueryFile), $"{query.Input}|{query.UserId}|{query.Language}", cancellationToken);
        Check();
        if (query.Input == "bad")
            return FeedResolution.Invalid("bad-input");
        if (query.Input == "badcode")
            return FeedResolution.Invalid("Bad Code");
        var prefix = folder.Read(FollowCaseAddon.FindsFile).Split(',').FirstOrDefault(p => query.Input.StartsWith(p, StringComparison.Ordinal));
        if (prefix is null)
            return FeedResolution.NotFound();
        var rest = prefix == "feed:" ? query.Input[prefix.Length..] : query.Input;
        return FeedResolution.Found("feed-" + rest, "Feed " + rest, $"https://images.example.org/{rest}.png");
    }

    public Task<FeedFetchResult> FetchAsync(FeedFetchContext context, CancellationToken cancellationToken)
    {
        Check();
        return Task.FromResult(new FeedFetchResult(null, null, [], null, false));
    }

    public Task<FeedPlayTarget?> GetPlayTargetAsync(FeedPlayQuery query, CancellationToken cancellationToken)
    {
        Check();
        if (query.EntryExternalId == "gone")
            return Task.FromResult<FeedPlayTarget?>(null);
        var engine = folder.Read(FollowCaseAddon.ModeFile) == FollowCaseModes.BadEngine ? Engines.VideoPlayer : Engines.AudioPlayer;
        return Task.FromResult<FeedPlayTarget?>(new FeedPlayTarget(engine,
            $$"""{"url":"https://media.example.org/{{query.SourceExternalId}}/{{query.EntryExternalId}}.mp3"}"""));
    }

    private void Check()
    {
        if (folder.Read(FollowCaseAddon.ModeFile) == FollowCaseModes.Throw)
            throw new InvalidOperationException("the follow case feed source broke.");
    }
}
