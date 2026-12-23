using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data.Addons;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The host side of the addon store with the Full fixture (criteria "Store (host parts)" and "Transactions"): every
/// scope through the fixture's store endpoints, both limits, the lifecycle of scoped rows, merge policies, the export,
/// the store upgrade at load and the rollback of a purge or user deletion an addon callback refuses. Both providers.
/// </summary>
public sealed class AddonStoreHostTests(PostgresFixture postgres)
{
    private const string Full = "org.example.full";
    private const string StoreLimitText = "The addon has no room for more data. Ask an admin.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Entry(string Key, JsonElement Value, long Version);

    private sealed record Page(IReadOnlyList<Entry> Entries, string? NextAfterKey);

    private sealed record Written(long Version);

    private sealed record Problem(string Code, string? AddonId, string? Detail);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Each_scope_writes_reads_lists_deletes_and_refuses_a_stale_version(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var item = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Movie");
        var user = await host.AddUserAsync();
        string[] scopes =
        [
            "global?", $"library?libraryId={library.Id}&", $"item?itemId={item.Id}&", $"user?userId={user}&", $"user-item?userId={user}&itemId={item.Id}&",
        ];

        foreach (var scope in scopes)
        {
            var (name, query) = (scope[..scope.IndexOf('?', StringComparison.Ordinal)], scope[(scope.IndexOf('?', StringComparison.Ordinal) + 1)..]);
            var created = await host.ReadAsync<Written>(await host.FullAsync(HttpMethod.Put, $"store/{name}/50%25_off?{query}", new { value = new { n = 1 } }));
            var updated = await host.ReadAsync<Written>(
                await host.FullAsync(HttpMethod.Put, $"store/{name}/50%25_off?{query}", new { value = new { n = 2 }, expectedVersion = created.Version }));
            var stale = await host.FullAsync(HttpMethod.Put, $"store/{name}/50%25_off?{query}", new { value = new { n = 3 }, expectedVersion = created.Version });
            var absentOnly = await host.FullAsync(HttpMethod.Put, $"store/{name}/50%25_off?{query}", new { value = 4, expectedVersion = AddonStoreService.ExpectAbsent });
            await host.ReadAsync<Written>(await host.FullAsync(HttpMethod.Put, $"store/{name}/500_off?{query}", new { value = "other" }));
            var read = await host.ReadAsync<Entry>(await host.FullAsync(HttpMethod.Get, $"store/{name}/50%25_off?{query}"));
            var listed = await host.ReadAsync<Page>(await host.FullAsync(HttpMethod.Get, $"store/{name}?{query}prefix=50%25"));
            var staleDelete = await host.FullAsync(HttpMethod.Delete, $"store/{name}/50%25_off?{query}expectedVersion={created.Version}");
            var deleted = await host.FullAsync(HttpMethod.Delete, $"store/{name}/50%25_off?{query}expectedVersion={updated.Version}");
            var gone = await host.FullAsync(HttpMethod.Get, $"store/{name}/50%25_off?{query}");

            Assert.Equal((0L, 1L), (created.Version, updated.Version));
            Assert.Equal(("50%_off", 2, 1L), (read.Key, read.Value.GetProperty("n").GetInt32(), read.Version));
            Assert.Equal(["50%_off"], listed.Entries.Select(e => e.Key));
            Assert.Equal("org.example.full.conflict", await ItemHost.CodeAsync(stale));
            Assert.Equal("org.example.full.conflict", await ItemHost.CodeAsync(absentOnly));
            Assert.Equal("org.example.full.conflict", await ItemHost.CodeAsync(staleDelete));
            Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound), (deleted.StatusCode, gone.StatusCode));
        }

        await using var context = await host.ContextAsync();
        var rows = await context.AddonData.AsNoTracking().Where(d => d.AddonId == Full && d.Key == "500_off")
            .Select(d => new { d.Scope, d.LibraryId, d.ItemId, d.UserId }).ToListAsync(Ct);
        Assert.Equal(
            [
                (AddonDataScope.Global, (Guid?)null, (Guid?)null, (Guid?)null), (AddonDataScope.Library, library.Id, null, null),
                (AddonDataScope.Item, null, item.Id, null), (AddonDataScope.User, null, null, user), (AddonDataScope.UserItem, null, item.Id, user),
            ],
            rows.Select(r => (r.Scope, r.LibraryId, r.ItemId, r.UserId)).OrderBy(r => r.Scope));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_value_over_256_KiB_and_a_full_addon_answer_store_limit(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await using var host = await AddonFixtures.StartAsync(db, settings: ("Addons:StoreLimitMiB", "1"));
        var justFits = new string('x', AddonStoreService.MaxValueBytes - 2);
        var tooLarge = new string('x', AddonStoreService.MaxValueBytes - 1);
        var chunk = new string('y', 200_000);

        var largest = await host.FullAsync(HttpMethod.Put, "store/global/largest", new { value = justFits });
        var over = await host.FullAsync(HttpMethod.Put, "store/global/over", new { value = tooLarge });
        await host.FullAsync(HttpMethod.Delete, "store/global/largest");
        var fills = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
            fills.Add((await host.FullAsync(HttpMethod.Put, $"store/global/chunk-{i}", new { value = chunk })).StatusCode);
        var full = await host.FullAsync(HttpMethod.Put, "store/global/chunk-5", new { value = chunk });
        var smaller = await host.FullAsync(HttpMethod.Put, "store/global/chunk-0", new { value = "small" });
        var fitsAgain = await host.FullAsync(HttpMethod.Put, "store/global/chunk-5", new { value = chunk });

        Assert.Equal(HttpStatusCode.OK, largest.StatusCode);
        Assert.Equal(new Problem("addon.store_limit", Full, StoreLimitText), await ProblemAsync(over, HttpStatusCode.Conflict));
        Assert.All(fills, status => Assert.Equal(HttpStatusCode.OK, status));
        Assert.Equal(new Problem("addon.store_limit", Full, StoreLimitText), await ProblemAsync(full, HttpStatusCode.Conflict));
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (smaller.StatusCode, fitsAgain.StatusCode));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Purge_library_deletion_and_user_deletion_remove_the_scoped_rows(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        var purged = await host.CreateLibraryAsync("Purged", ItemHost.Movies, host.Folder("purged"));
        var deletedLibrary = await host.CreateLibraryAsync("Deleted", ItemHost.Movies, host.Folder("deleted"));
        var gone = await host.AddItemAsync(purged.Id, VideoKinds.Movie, "Gone", removedAt: DateTimeOffset.UtcNow);
        var kept = await host.AddItemAsync(purged.Id, VideoKinds.Movie, "Kept");
        var inDeleted = await host.AddItemAsync(deletedLibrary.Id, VideoKinds.Movie, "In deleted");
        var leaving = await host.AddUserAsync();
        var staying = await host.AddUserAsync();
        string[] writes =
        [
            $"item/k?itemId={gone.Id}", $"user-item/k?userId={staying}&itemId={gone.Id}", $"item/k?itemId={kept.Id}",
            $"library/k?libraryId={deletedLibrary.Id}", $"item/k?itemId={inDeleted.Id}", $"user-item/k?userId={staying}&itemId={inDeleted.Id}",
            $"library/k?libraryId={purged.Id}",
            $"user/k?userId={leaving}", $"user-item/k?userId={leaving}&itemId={kept.Id}", $"user/k?userId={staying}", "global/k",
        ];
        foreach (var write in writes)
            await host.ReadAsync<Written>(await host.FullAsync(HttpMethod.Put, "store/" + write, new { value = true }));

        var purge = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/items/{gone.Id}?purge=true"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(purge.JobId);
        var libraryDeletion = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/libraries/{deletedLibrary.Id}"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(libraryDeletion.JobId);
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/users/{leaving}")).StatusCode);

        await using var context = await host.ContextAsync();
        var left = await context.AddonData.AsNoTracking().Where(d => d.AddonId == Full && d.Key == "k")
            .Select(d => new { d.Scope, d.LibraryId, d.ItemId, d.UserId }).ToListAsync(Ct);
        Assert.Equal(
            [
                (AddonDataScope.Global, (Guid?)null, (Guid?)null, (Guid?)null), (AddonDataScope.Library, purged.Id, null, null),
                (AddonDataScope.Item, null, kept.Id, null), (AddonDataScope.User, null, null, staying),
            ],
            left.Select(r => (r.Scope, r.LibraryId, r.ItemId, r.UserId)).OrderBy(r => r.Scope));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Merge_keeps_the_target_keeps_the_newer_value_or_asks_the_addon_by_key_prefix(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var from = await host.AddItemAsync(library.Id, VideoKinds.Movie, "From");
        var into = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Into");
        foreach (var key in new[] { "plain", "newer:old-source", "custom:c" })
            await host.ReadAsync<Written>(await host.FullAsync(HttpMethod.Put, $"store/item/{key}?itemId={from.Id}", new { value = "source" }));
        foreach (var key in new[] { "plain", "newer:old-source", "newer:new-source", "custom:c" })
            await host.ReadAsync<Written>(await host.FullAsync(HttpMethod.Put, $"store/item/{key}?itemId={into.Id}", new { value = "target" }));
        await host.ReadAsync<Written>(await host.FullAsync(HttpMethod.Put, $"store/item/newer:new-source?itemId={from.Id}", new { value = "source" }));
        await host.ReadAsync<Written>(await host.FullAsync(HttpMethod.Put, $"store/item/only-source?itemId={from.Id}", new { value = "source" }));

        var merge = new ItemMerge(library.Id, [new ItemMergePair(from.Id, into.Id)], []);
        await using (var db = await host.ContextAsync())
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            await host.Host.Services.GetServices<IItemMergeParticipant>().Single(p => p.Module == "addons").ApplyAsync(db, merge, Ct);
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        var page = await host.ReadAsync<Page>(await host.FullAsync(HttpMethod.Get, $"store/item?itemId={into.Id}"));
        var values = page.Entries.ToDictionary(e => e.Key, e => e.Value.GetRawText());
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["custom:c"] = """{"Source":"source","Target":"target"}""",
                ["newer:new-source"] = "\"source\"",
                ["newer:old-source"] = "\"target\"",
                ["only-source"] = "\"source\"",
                ["plain"] = "\"target\"",
            },
            values);
        Assert.Empty((await host.ReadAsync<Page>(await host.FullAsync(HttpMethod.Get, $"store/item?itemId={from.Id}"))).Entries);
        Assert.Equal(1, (await host.CountersAsync())["store-item-merge"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_full_export_lists_the_user_rows_and_the_export_part_under_addons(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var item = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Movie");
        var user = await host.AddUserAsync();
        var other = await host.AddUserAsync();
        await host.ReadAsync<Written>(await host.FullAsync(HttpMethod.Put, "store/user/theme", new { value = "dark" }, user));
        await host.ReadAsync<Written>(await host.FullAsync(HttpMethod.Put, $"store/user-item/rating?itemId={item.Id}", new { value = 4 }, user));
        await host.ReadAsync<Written>(await host.FullAsync(HttpMethod.Put, "store/user/theme", new { value = "light" }, other));
        await host.ReadAsync<Written>(await host.FullAsync(HttpMethod.Put, "store/global/theme", new { value = "global" }));

        var export = JsonNode.Parse(await (await host.SendAsync(HttpMethod.Get, "/users/me/export?scope=full", userId: user)).Content.ReadAsStringAsync(Ct))!;

        var addon = export["addons"]![Full]!;
        Assert.Equal("dark", (string?)addon["user"]!["theme"]);
        var row = Assert.Single(addon["userItem"]!.AsArray())!;
        Assert.Equal((item.Id, "rating", 4), ((Guid)row["itemId"]!, (string)row["key"]!, (int)row["value"]!));
        Assert.Equal((user, "full"), ((Guid)addon["extra"]!["userId"]!, (string)addon["extra"]!["source"]!));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_lower_stored_schema_runs_the_upgrade_once_and_stores_the_new_version(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full, storeSchemaVersion: 0);

        var first = await AddonFixtures.StartAsync(db);
        var firstCounters = await first.CountersAsync();
        await first.StopAsync();
        var afterFirst = (await AddonFixtures.StateAsync(db, Full)).StoreSchemaVersion;
        await using var second = await AddonFixtures.StartAsync(db);
        var secondCounters = await second.CountersAsync();
        var last = await second.ReadAsync<Entry>(await second.FullAsync(HttpMethod.Get, "store/global/last:upgrade"));

        Assert.Equal((1, 1, 1), (firstCounters["upgrade"], afterFirst, secondCounters["upgrade"]));
        Assert.Equal((0, 1), (last.Value.GetProperty("From").GetInt32(), last.Value.GetProperty("To").GetInt32()));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failing_upgrade_rolls_back_and_fails_only_that_addon(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full, storeSchemaVersion: 0);
        await AddonFixtures.InstallAsync(db, AddonFixture.Old);
        await AddonFixtures.WriteGlobalAsync(db, Full, "switch:fail-upgrade", "true");

        await using var host = await AddonFixtures.StartAsync(db);

        var state = await AddonFixtures.StateAsync(db, Full);
        await using var context = await host.ContextAsync();
        var counters = await context.AddonData.AsNoTracking().CountAsync(d => d.AddonId == Full && d.Key.StartsWith("count:"), Ct);
        Assert.Equal((AddonStatus.Failed, 0, 0), (state.Status, state.StoreSchemaVersion, counters));
        Assert.Contains("The Full fixture's store upgrade fails by request.", state.Reason, StringComparison.Ordinal);
        Assert.Equal(AddonStatus.Loaded, (await AddonFixtures.StateAsync(db, AddonFixture.Old.Id)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await host.FullAsync(HttpMethod.Get, "counters")).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_throwing_purge_callback_rolls_the_purge_back_and_fails_the_job_naming_the_addon(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Movie", removedAt: DateTimeOffset.UtcNow);
        await host.ReadAsync<Written>(await host.FullAsync(HttpMethod.Put, $"store/item/k?itemId={movie.Id}", new { value = 1 }));
        await host.SwitchAsync("fail-purge");

        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/items/{movie.Id}?purge=true"), HttpStatusCode.Accepted);
        var job = await host.WaitForJobAsync(accepted.JobId, JobState.Failed);

        var notice = Assert.Single(await host.NoticesAsync(AddonErrors.Failed));
        await using var context = await host.ContextAsync();
        Assert.Equal(AddonErrors.Failed, job.Error);
        Assert.Equal(Full, notice.Scope);
        Assert.StartsWith($"Purging item {movie.Id} failed in addon org.example.full: The Full fixture fails by request (fail-purge).", notice.Message,
            StringComparison.Ordinal);
        Assert.True(await context.Items.AnyAsync(i => i.Id == movie.Id, Ct));
        Assert.True(await context.AddonData.AnyAsync(d => d.AddonId == Full && d.ItemId == movie.Id && d.Key == "k", Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_throwing_user_deletion_callback_keeps_the_user_and_answers_409(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        var user = await host.AddUserAsync();
        await host.ReadAsync<Written>(await host.FullAsync(HttpMethod.Put, "store/user/k", new { value = 1 }, user));
        await host.SwitchAsync("fail-user-deletion");

        var response = await host.SendAsync(HttpMethod.Delete, $"/users/{user}");

        await using var context = await host.ContextAsync();
        Assert.Equal(new Problem(AddonErrors.Failed, Full, "An addon failed, so nothing was changed. Try again later or ask an admin."), await ProblemAsync(response, HttpStatusCode.Conflict));
        Assert.True(await context.Users.AnyAsync(u => u.Id == user, Ct));
        Assert.True(await context.AddonData.AnyAsync(d => d.AddonId == Full && d.UserId == user && d.Key == "k", Ct));
        Assert.Equal(Full, Assert.Single(await host.NoticesAsync(AddonErrors.Failed)).Scope);
    }

    private static async Task<Problem> ProblemAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{response.StatusCode}: {body}");
        var root = JsonDocument.Parse(body).RootElement;
        string? Text(string name) => root.TryGetProperty(name, out var value) ? value.GetString() : null;
        return new Problem(root.GetProperty("code").GetString()!, Text("addonId"), Text("detail"));
    }
}
