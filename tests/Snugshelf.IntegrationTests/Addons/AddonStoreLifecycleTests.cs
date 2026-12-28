using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.Data.Addons;
using Snugshelf.Data.Items;
using Snugshelf.Data.Users;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Api;
using Snugshelf.Server.Users;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// Data level of the addon store in core operations (work package "Store" and "Transactions"): addon callbacks after
/// purge, library deletion, merge and user deletion inside the core transaction, a throwing callback rolling the
/// operation back and naming the addon, merge policies per key, and the export part <c>addons</c>. Both providers.
/// </summary>
public sealed class AddonStoreLifecycleTests(PostgresFixture postgres)
{
    private const string Addon = "org.example.books";
    private const string Other = "org.example.other";

    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AddonData Row(AddonDataScope scope, string key, string value = "1", Guid? library = null, Guid? item = null, Guid? user = null,
        string addon = Addon, DateTimeOffset? at = null) =>
        AddonData.Create(addon, scope, key, value, at ?? T0, library, item, user);

    private static Task<ItemHost> StartAsync(DatabaseKind kind, PostgresFixture postgres, Callback callback) =>
        ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<IAddonLifecycleCallbacks>(new CallbackList(callback)));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Purge_callback_runs_after_the_store_rows_of_the_batch_are_gone(DatabaseKind kind)
    {
        var callback = new Callback(Addon);
        await using var host = await StartAsync(kind, postgres, callback);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Movie", removedAt: DateTimeOffset.UtcNow);
        await using (var db = await host.ContextAsync())
        {
            db.AddonData.AddRange(Row(AddonDataScope.Item, "movie", item: movie.Id), Row(AddonDataScope.Global, "global"));
            await db.SaveChangesAsync(Ct);
        }

        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/items/{movie.Id}?purge=true"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);

        var call = Assert.Single(callback.Purges);
        Assert.Equal((PurgeReason.ItemPurge, library.Id, 0), (call.Batch.Reason, call.Batch.LibraryId, call.RowsLeft));
        Assert.Equal([movie.Id], call.Batch.ItemIds);
        await using var check = await host.ContextAsync();
        Assert.Equal(["global"], await check.AddonData.Select(d => d.Key).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_throwing_purge_callback_rolls_the_purge_back_and_fails_the_job_with_a_notice_naming_the_addon(DatabaseKind kind)
    {
        var callback = new Callback(Addon) { ThrowOnPurge = true };
        await using var host = await StartAsync(kind, postgres, callback);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Movie", removedAt: DateTimeOffset.UtcNow);
        await using (var db = await host.ContextAsync())
        {
            db.AddonData.Add(Row(AddonDataScope.Item, "movie", item: movie.Id));
            await db.SaveChangesAsync(Ct);
        }

        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/items/{movie.Id}?purge=true"), HttpStatusCode.Accepted);
        var job = await host.WaitForJobAsync(accepted.JobId, JobState.Failed);

        await using var check = await host.ContextAsync();
        Assert.Equal(AddonStoreErrors.Failed, job.Error);
        Assert.True(await check.Items.AnyAsync(i => i.Id == movie.Id, Ct));
        Assert.Equal(["movie"], await check.AddonData.Select(d => d.Key).ToListAsync(Ct));
        var notice = await check.AdminNotices.SingleAsync(n => n.Code == AddonStoreErrors.Failed, Ct);
        Assert.Equal(Addon, notice.Scope);
        Assert.Contains(movie.Id.ToString(), notice.Message, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_throwing_callback_stops_a_library_deletion_with_addon_failed_and_keeps_the_library(DatabaseKind kind)
    {
        var callback = new Callback(Addon) { ThrowOnPurge = true };
        await using var host = await StartAsync(kind, postgres, callback);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Movie");
        await using (var db = await host.ContextAsync())
        {
            db.AddonData.AddRange(Row(AddonDataScope.Item, "movie", item: movie.Id), Row(AddonDataScope.Library, "library", library: library.Id));
            await db.SaveChangesAsync(Ct);
        }

        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/libraries/{library.Id}"), HttpStatusCode.Accepted);
        var job = await host.WaitForJobAsync(accepted.JobId, JobState.Failed);

        await using var check = await host.ContextAsync();
        Assert.Equal(AddonStoreErrors.Failed, job.Error);
        Assert.NotNull((await check.Libraries.SingleAsync(l => l.Id == library.Id, Ct)).DeletingAt);
        Assert.Equal(["library", "movie"], await check.AddonData.OrderBy(d => d.Key).Select(d => d.Key).ToListAsync(Ct));
        Assert.Equal(Addon, (await check.AdminNotices.SingleAsync(n => n.Code == AddonStoreErrors.Failed, Ct)).Scope);
        Assert.False(await check.AdminNotices.AnyAsync(n => n.Code == LibraryDeleteJobHandler.FailedCode, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task User_deletion_runs_the_callback_after_the_rows_and_a_throwing_one_keeps_the_user(DatabaseKind kind)
    {
        var callback = new Callback(Addon);
        await using var host = await StartAsync(kind, postgres, callback);
        var gone = await host.AddUserAsync();
        var kept = await host.AddUserAsync();
        await using (var db = await host.ContextAsync())
        {
            db.AddonData.AddRange(Row(AddonDataScope.User, "gone", user: gone), Row(AddonDataScope.User, "kept", user: kept));
            await db.SaveChangesAsync(Ct);
        }
        var users = host.Host.Services.GetRequiredService<UserAdminService>();

        callback.ThrowOnUser = true;
        var failure = await Assert.ThrowsAsync<AddonFailureException>(() => users.DeleteAsync(host.AdminId, kept, purgeHistory: false, ip: null, Ct));
        callback.ThrowOnUser = false;
        var deleted = await users.DeleteAsync(host.AdminId, gone, purgeHistory: false, ip: null, Ct);

        Assert.Equal(Addon, failure.AddonId);
        Assert.Null(deleted.Code);
        Assert.Equal([(kept, 1), (gone, 1)], callback.UsersBefore);
        Assert.Equal([(kept, 0), (gone, 0)], callback.Users);
        await using var check = await host.ContextAsync();
        Assert.True(await check.Users.AnyAsync(u => u.Id == kept, Ct));
        Assert.False(await check.Users.AnyAsync(u => u.Id == gone, Ct));
        Assert.Equal(["kept"], await check.AddonData.Select(d => d.Key).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Merge_follows_keep_target_keep_newer_and_custom_per_key(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var (library, from, into, user) = await SeedMergeAsync(contexts);
        await using (var db = contexts.CreateDbContext())
        {
            db.AddonData.AddRange(
                Row(AddonDataScope.Item, "plain", "\"source\"", item: from),
                Row(AddonDataScope.Item, "plain", "\"target\"", item: into),
                Row(AddonDataScope.Item, "newer/source", "\"source\"", item: from, at: T0.AddHours(2)),
                Row(AddonDataScope.Item, "newer/source", "\"target\"", item: into, at: T0.AddHours(1)),
                Row(AddonDataScope.UserItem, "newer/target", "\"source\"", item: from, user: user, at: T0.AddHours(1)),
                Row(AddonDataScope.UserItem, "newer/target", "\"target\"", item: into, user: user, at: T0.AddHours(2)),
                Row(AddonDataScope.Item, "sum", "2", item: from),
                Row(AddonDataScope.Item, "sum", "3", item: into),
                Row(AddonDataScope.Item, "sum", "\"other addon\"", item: from, addon: Other),
                Row(AddonDataScope.Item, "only-source", "\"moved\"", item: from));
            await db.SaveChangesAsync(Ct);
        }
        var conflicts = new List<AddonMergeConflict>();
        var policies = new Policies(new Dictionary<string, AddonMergeRule>
        {
            ["newer/"] = new(AddonMergePolicy.KeepNewer),
            ["sum"] = new(AddonMergePolicy.Custom, (_, conflict, _) =>
            {
                conflicts.Add(conflict);
                return Task.FromResult((int.Parse(conflict.Source.Value) + int.Parse(conflict.Target.Value)).ToString());
            }),
        });
        var callback = new Callback(Addon);
        var time = new FakeTimeProvider(T0.AddDays(1));
        var merge = new ItemMerge(library, [new ItemMergePair(from, into)], []);

        await using (var db = contexts.CreateDbContext())
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            await new AddonDataMergeParticipant(policies, new CallbackList(callback), time).ApplyAsync(db, merge, Ct);
            await transaction.CommitAsync(Ct);
        }

        await using var check = contexts.CreateDbContext();
        var rows = await check.AddonData.AsNoTracking().OrderBy(d => d.AddonId).ThenBy(d => d.Key).ToListAsync(Ct);
        Assert.All(rows, r => Assert.Equal(into, r.ItemId));
        Assert.Equal(
            [(Addon, "newer/source", "\"source\""), (Addon, "newer/target", "\"target\""), (Addon, "only-source", "\"moved\""), (Addon, "plain", "\"target\""),
                (Addon, "sum", "5"), (Other, "sum", "\"other addon\"")],
            rows.Select(r => (r.AddonId, r.Key, r.Value)));
        var summed = rows.Single(r => r.AddonId == Addon && r.Key == "sum");
        Assert.Equal((T0.AddDays(1), 1L), (summed.UpdatedAt, summed.Version));
        var conflict = Assert.Single(conflicts);
        Assert.Equal((from, into, "2", "3"), (conflict.FromItemId, conflict.IntoItemId, conflict.Source.Value, conflict.Target.Value));
        Assert.Equal([merge], callback.Merges);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_throwing_custom_merge_names_the_addon_and_rolls_back(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var (library, from, into, _) = await SeedMergeAsync(contexts);
        await using (var db = contexts.CreateDbContext())
        {
            db.AddonData.AddRange(
                Row(AddonDataScope.Item, "other", item: from),
                Row(AddonDataScope.Item, "sum", "2", item: from),
                Row(AddonDataScope.Item, "sum", "3", item: into));
            await db.SaveChangesAsync(Ct);
        }
        var policies = new Policies(new Dictionary<string, AddonMergeRule>
        {
            ["sum"] = new(AddonMergePolicy.Custom, (_, _, _) => throw new InvalidOperationException("cannot merge")),
        });
        var merge = new ItemMerge(library, [new ItemMergePair(from, into)], []);

        AddonFailureException failure;
        await using (var db = contexts.CreateDbContext())
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            failure = await Assert.ThrowsAsync<AddonFailureException>(() =>
                new AddonDataMergeParticipant(policies, new NoAddonLifecycleCallbacks(), TimeProvider.System).ApplyAsync(db, merge, Ct));
        }

        Assert.Equal((Addon, "cannot merge"), (failure.AddonId, failure.InnerException!.Message));
        await using var check = contexts.CreateDbContext();
        var rows = await check.AddonData.OrderBy(d => d.Key).ThenBy(d => d.Value).Select(d => new { d.Key, d.Value, d.ItemId }).ToListAsync(Ct);
        Assert.Equal([("other", "1", (Guid?)from), ("sum", "2", from), ("sum", "3", into)], rows.Select(r => (r.Key, r.Value, r.ItemId)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Export_lists_the_users_store_rows_and_addon_parts_under_addons(DatabaseKind kind)
    {
        var part = new ExportPart(Other, "stats", new JsonObject { ["plays"] = 3 });
        await using var host = await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<IAddonExportParts>(new ExportParts([part])));
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Movie");
        var user = await host.AddUserAsync();
        var other = await host.AddUserAsync();
        await using (var db = await host.ContextAsync())
        {
            db.AddonData.AddRange(
                Row(AddonDataScope.User, "theme", "{\"dark\":true}", user: user),
                Row(AddonDataScope.UserItem, "progress", "42", item: movie.Id, user: user),
                Row(AddonDataScope.User, "theme", "\"not mine\"", user: other),
                Row(AddonDataScope.Global, "$secret:token", "\"cipher\""),
                Row(AddonDataScope.Item, "item-only", item: movie.Id));
            await db.SaveChangesAsync(Ct);
        }

        var history = JsonNode.Parse(await (await host.SendAsync(HttpMethod.Get, "/users/me/export", userId: user)).Content.ReadAsStringAsync(Ct))!.AsObject();
        var full = JsonNode.Parse(await (await host.SendAsync(HttpMethod.Get, "/users/me/export?scope=full", userId: user)).Content.ReadAsStringAsync(Ct))!.AsObject();

        Assert.False(history.ContainsKey("addons"));
        var addons = full["addons"]!.AsObject();
        Assert.Equal([Addon, Other], addons.Select(a => a.Key));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("{\"dark\":true}"), addons[Addon]!["user"]!["theme"]));
        Assert.Single(addons[Addon]!["user"]!.AsObject());
        var progress = Assert.Single(addons[Addon]!["userItem"]!.AsArray())!;
        Assert.Equal((movie.Id.ToString("D"), "progress", 42), (progress["itemId"]!.GetValue<string>(), progress["key"]!.GetValue<string>(), progress["value"]!.GetValue<int>()));
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("{\"user\":{},\"userItem\":[],\"stats\":{\"plays\":3}}"), addons[Other]));
        Assert.Equal([user], part.Users);
    }

    private static async Task<(Guid Library, Guid From, Guid Into, Guid User)> SeedMergeAsync(SnugshelfDbContextFactory contexts)
    {
        await using var db = contexts.CreateDbContext();
        var library = new Library { Name = "Movies", Type = VideoTypeNames.Movies, CreatedAt = T0 };
        var user = new User { Name = "anna", NameKey = "ANNA", CreatedAt = T0 };
        Item Movie(string title) => new()
        {
            LibraryId = library.Id, Kind = VideoKinds.Movie, Title = title, SortTitle = title, AddedAt = T0, AddedAtSource = AddedAtSource.Scan,
            CreatedAt = T0, UpdatedAt = T0,
        };
        var from = Movie("From");
        var into = Movie("Into");
        db.Libraries.Add(library);
        db.Users.Add(user);
        db.Items.AddRange(from, into);
        await db.SaveChangesAsync(Ct);
        return (library.Id, from.Id, into.Id, user.Id);
    }

    private sealed class Policies(IReadOnlyDictionary<string, AddonMergeRule> rules) : IAddonMergePolicies
    {
        public AddonMergeRule Resolve(string addonId, string key) =>
            addonId == Addon && rules.Where(r => key.StartsWith(r.Key, StringComparison.Ordinal)).Select(r => r.Value).FirstOrDefault() is { } rule
                ? rule
                : AddonMergeRule.KeepTarget;
    }

    private sealed class CallbackList(params IAddonLifecycleCallback[] callbacks) : IAddonLifecycleCallbacks
    {
        public IReadOnlyList<IAddonLifecycleCallback> Callbacks { get; } = callbacks;
    }

    private sealed class Callback(string addonId) : IAddonLifecycleCallback
    {
        public string AddonId => addonId;

        public bool ThrowOnPurge { get; init; }

        public bool ThrowOnUser { get; set; }

        public List<(PurgeBatch Batch, int RowsLeft)> Purges { get; } = [];

        public List<ItemMerge> Merges { get; } = [];

        public List<(Guid UserId, int RowsLeft)> UsersBefore { get; } = [];

        public List<(Guid UserId, int RowsLeft)> Users { get; } = [];

        public async Task OnItemsPurgedAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken)
        {
            var ids = batch.ItemIds.Select(i => (Guid?)i).ToList();
            Purges.Add((batch, await db.AddonData.CountAsync(d => ids.Contains(d.ItemId), cancellationToken)));
            if (ThrowOnPurge)
                throw new InvalidOperationException("purge callback broke");
        }

        public Task OnItemsMergedAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken)
        {
            Merges.Add(merge);
            return Task.CompletedTask;
        }

        public async Task OnUserDeletingAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            Guid? user = context.UserId;
            UsersBefore.Add((context.UserId, await db.AddonData.CountAsync(d => d.UserId == user, cancellationToken)));
        }

        public async Task OnUserDeletedAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
        {
            Guid? user = userId;
            Users.Add((userId, await db.AddonData.CountAsync(d => d.UserId == user, cancellationToken)));
            if (ThrowOnUser)
                throw new InvalidOperationException("user callback broke");
        }
    }

    private sealed class ExportParts(IReadOnlyList<IAddonExportPart> parts) : IAddonExportParts
    {
        public IReadOnlyList<IAddonExportPart> Parts => parts;
    }

    private sealed class ExportPart(string addonId, string name, JsonNode content) : IAddonExportPart
    {
        public string AddonId => addonId;

        public string Name => name;

        public List<Guid> Users { get; } = [];

        public Task<JsonNode?> ExportAsync(Guid userId, CancellationToken cancellationToken)
        {
            Users.Add(userId);
            return Task.FromResult<JsonNode?>(content.DeepClone());
        }
    }
}
