using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.Data.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// Data level of the addon store (ADDONS.md 6.2, work package "Store" and "Secrets"): CRUD per scope, prefix listing
/// with LIKE wildcards, versions, limits, reserved secret rows and the schema upgrade runner. Both providers.
/// </summary>
public sealed class AddonStoreTests(PostgresFixture postgres)
{
    private const string Addon = "org.example.books";
    private const string Other = "org.example.other";
    private const long NoLimit = long.MaxValue;

    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly AddonSecretCipher Reverse = new(s => "enc:" + new string(s.Reverse().ToArray()), s => new string(s[4..].Reverse().ToArray()));

    private sealed record Setup(TestDatabase Database, SnugshelfDbContextFactory Contexts, FakeTimeProvider Time, AddonStoreService Store,
        Guid Library, Guid Item, Guid User) : IDisposable
    {
        public void Dispose() => Database.Dispose();
    }

    private async Task<Setup> SetupAsync(DatabaseKind kind)
    {
        var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var time = new FakeTimeProvider(T0);
        await using var db = contexts.CreateDbContext();
        var user = new User { Name = "anna", NameKey = "ANNA", CreatedAt = T0 };
        var library = new Library { Name = "Books", Type = LibraryTypeNames.Movies, CreatedAt = T0 };
        db.Users.Add(user);
        db.Libraries.Add(library);
        var item = new Item
        {
            LibraryId = library.Id, Kind = VideoKinds.Movie, Title = "One", SortTitle = "One", AddedAt = T0, AddedAtSource = AddedAtSource.Scan,
            CreatedAt = T0, UpdatedAt = T0,
        };
        db.Items.Add(item);
        await db.SaveChangesAsync(Ct);
        return new Setup(database, contexts, time, new AddonStoreService(time), library.Id, item.Id, user.Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_scope_writes_reads_lists_and_deletes_its_own_rows(DatabaseKind kind)
    {
        using var s = await SetupAsync(kind);
        AddonStoreScope[] scopes =
        [
            AddonStoreScope.Global, AddonStoreScope.Library(s.Library), AddonStoreScope.Item(s.Item), AddonStoreScope.User(s.User),
            AddonStoreScope.UserItem(s.User, s.Item),
        ];
        await using var db = s.Contexts.CreateDbContext();
        var written = new List<AddonStoreStatus>();
        foreach (var (scope, index) in scopes.Select((x, i) => (x, i)))
            written.Add((await s.Store.SetAsync(db, Addon, scope, "k", $"{{\"n\":{index}}}", null, NoLimit, Ct)).Status);

        var read = new List<string?>();
        var listed = new List<int>();
        foreach (var scope in scopes)
        {
            read.Add((await s.Store.GetAsync(db, Addon, scope, "k", Ct)).Entry?.Value);
            listed.Add((await s.Store.ListAsync(db, Addon, scope, "", null, 10, Ct)).Entries.Count);
        }
        var deleted = (await s.Store.DeleteAsync(db, Addon, AddonStoreScope.Item(s.Item), "k", null, Ct)).Status;
        var afterDelete = (await s.Store.GetAsync(db, Addon, AddonStoreScope.Item(s.Item), "k", Ct)).Status;
        var deletedAgain = (await s.Store.DeleteAsync(db, Addon, AddonStoreScope.Item(s.Item), "k", null, Ct)).Status;
        var otherAddon = (await s.Store.GetAsync(db, Other, AddonStoreScope.Global, "k", Ct)).Status;

        Assert.All(written, w => Assert.Equal(AddonStoreStatus.Ok, w));
        Assert.Equal(["{\"n\":0}", "{\"n\":1}", "{\"n\":2}", "{\"n\":3}", "{\"n\":4}"], read);
        Assert.Equal([1, 1, 1, 1, 1], listed);
        Assert.Equal((AddonStoreStatus.Ok, AddonStoreStatus.NotFound, AddonStoreStatus.NotFound, AddonStoreStatus.NotFound),
            (deleted, afterDelete, deletedAgain, otherAddon));
        await using var check = s.Contexts.CreateDbContext();
        Assert.Equal(4, await check.AddonData.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Versions_guard_updates_creates_and_deletes(DatabaseKind kind)
    {
        using var s = await SetupAsync(kind);
        await using var db = s.Contexts.CreateDbContext();
        var scope = AddonStoreScope.User(s.User);

        var created = await s.Store.SetAsync(db, Addon, scope, "k", "1", AddonStoreService.ExpectAbsent, NoLimit, Ct);
        var createdTwice = await s.Store.SetAsync(db, Addon, scope, "k", "2", AddonStoreService.ExpectAbsent, NoLimit, Ct);
        s.Time.Advance(TimeSpan.FromMinutes(5));
        var updated = await s.Store.SetAsync(db, Addon, scope, "k", "3", created.Entry!.Version, NoLimit, Ct);
        var stale = await s.Store.SetAsync(db, Addon, scope, "k", "4", created.Entry.Version, NoLimit, Ct);
        var missing = await s.Store.SetAsync(db, Addon, scope, "other", "5", 0, NoLimit, Ct);
        var staleDelete = await s.Store.DeleteAsync(db, Addon, scope, "k", created.Entry.Version, Ct);
        var stored = await s.Store.GetAsync(db, Addon, scope, "k", Ct);
        var delete = await s.Store.DeleteAsync(db, Addon, scope, "k", updated.Entry!.Version, Ct);

        Assert.Equal((AddonStoreStatus.Ok, AddonStoreStatus.Conflict, AddonStoreStatus.Ok, AddonStoreStatus.Conflict, AddonStoreStatus.Conflict),
            (created.Status, createdTwice.Status, updated.Status, stale.Status, missing.Status));
        Assert.Equal(created.Entry.Version + 1, updated.Entry.Version);
        Assert.Equal(("3", updated.Entry.Version, T0.AddMinutes(5)), (stored.Entry!.Value, stored.Entry.Version, stored.Entry.UpdatedAt));
        Assert.Equal((AddonStoreStatus.Conflict, AddonStoreStatus.Ok), (staleDelete.Status, delete.Status));
        Assert.Equal("addon.store_conflict", stale.Code);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Prefix_listing_takes_percent_and_underscore_literally_keeps_case_and_pages_by_key(DatabaseKind kind)
    {
        using var s = await SetupAsync(kind);
        await using var db = s.Contexts.CreateDbContext();
        foreach (var key in new[] { "a%b/1", "a%b/2", "a%b/3", "axb/1", "A%B/1", "a_b/1", "a%c/1", "a\\b/1" })
            Assert.Equal(AddonStoreStatus.Ok, (await s.Store.SetAsync(db, Addon, AddonStoreScope.Global, key, "true", null, NoLimit, Ct)).Status);
        await s.Store.SetAsync(db, Other, AddonStoreScope.Global, "a%b/9", "true", null, NoLimit, Ct);

        var first = await s.Store.ListAsync(db, Addon, AddonStoreScope.Global, "a%b/", null, 2, Ct);
        var second = await s.Store.ListAsync(db, Addon, AddonStoreScope.Global, "a%b/", first.NextAfterKey, 2, Ct);
        var underscore = await s.Store.ListAsync(db, Addon, AddonStoreScope.Global, "a_", null, 10, Ct);
        var backslash = await s.Store.ListAsync(db, Addon, AddonStoreScope.Global, "a\\", null, 10, Ct);

        Assert.Equal(["a%b/1", "a%b/2"], first.Entries.Select(e => e.Key));
        Assert.Equal("a%b/2", first.NextAfterKey);
        Assert.Equal(["a%b/3"], second.Entries.Select(e => e.Key));
        Assert.Null(second.NextAfterKey);
        Assert.Equal(["a_b/1"], underscore.Entries.Select(e => e.Key));
        Assert.Equal(["a\\b/1"], backslash.Entries.Select(e => e.Key));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_value_may_have_256_KiB_in_UTF8_bytes_and_not_one_more(DatabaseKind kind)
    {
        using var s = await SetupAsync(kind);
        await using var db = s.Contexts.CreateDbContext();
        var exact = JsonSerializer.Serialize(new string('a', AddonStoreService.MaxValueBytes - 2));
        // Two bytes per character: fewer characters than the limit, but too many bytes.
        var wide = JsonSerializer.Serialize(new string('ä', AddonStoreService.MaxValueBytes / 2), new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

        var fits = await s.Store.SetAsync(db, Addon, AddonStoreScope.Global, "exact", exact, null, NoLimit, Ct);
        var over = await s.Store.SetAsync(db, Addon, AddonStoreScope.Global, "over", JsonSerializer.Serialize(new string('a', AddonStoreService.MaxValueBytes - 1)), null, NoLimit, Ct);
        var tooWide = await s.Store.SetAsync(db, Addon, AddonStoreScope.Global, "wide", wide, null, NoLimit, Ct);

        Assert.True(wide.Length < AddonStoreService.MaxValueBytes);
        Assert.Equal((AddonStoreStatus.Ok, AddonStoreStatus.StoreLimit, AddonStoreStatus.StoreLimit), (fits.Status, over.Status, tooWide.Status));
        Assert.Equal("addon.store_limit", over.Code);
        await using var check = s.Contexts.CreateDbContext();
        Assert.Equal(["exact"], await check.AddonData.Select(d => d.Key).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_addon_total_counts_its_own_values_once_and_neither_secrets_nor_other_addons(DatabaseKind kind)
    {
        using var s = await SetupAsync(kind);
        var secrets = new AddonSecretStore(s.Contexts, s.Time);
        await secrets.SetAsync(Addon, "token", new string('s', 500), Reverse, Ct);
        await using var db = s.Contexts.CreateDbContext();
        await s.Store.SetAsync(db, Other, AddonStoreScope.Global, "big", JsonSerializer.Serialize(new string('o', 500)), null, NoLimit, Ct);
        const long limit = 20;

        var first = await s.Store.SetAsync(db, Addon, AddonStoreScope.Global, "a", "\"12345678\"", null, limit, Ct);
        var second = await s.Store.SetAsync(db, Addon, AddonStoreScope.User(s.User), "b", "\"12345678\"", null, limit, Ct);
        var overflow = await s.Store.SetAsync(db, Addon, AddonStoreScope.Item(s.Item), "c", "\"1\"", null, limit, Ct);
        var shrink = await s.Store.SetAsync(db, Addon, AddonStoreScope.Global, "a", "\"123456\"", null, limit, Ct);
        var growOver = await s.Store.SetAsync(db, Addon, AddonStoreScope.Global, "a", "\"123456789\"", null, limit, Ct);
        var total = await AddonStoreService.TotalCharsAsync(db, Addon, Ct);

        Assert.Equal((AddonStoreStatus.Ok, AddonStoreStatus.Ok, AddonStoreStatus.StoreLimit, AddonStoreStatus.Ok, AddonStoreStatus.StoreLimit),
            (first.Status, second.Status, overflow.Status, shrink.Status, growOver.Status));
        Assert.Equal(18, total);
        Assert.Equal("\"123456\"", (await s.Store.GetAsync(db, Addon, AddonStoreScope.Global, "a", Ct)).Entry!.Value);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Secrets_round_trip_encrypted_stay_out_of_the_store_and_belong_to_their_addon(DatabaseKind kind)
    {
        using var s = await SetupAsync(kind);
        var secrets = new AddonSecretStore(s.Contexts, s.Time);
        await using var db = s.Contexts.CreateDbContext();
        await s.Store.SetAsync(db, Addon, AddonStoreScope.Global, "plain", "1", null, NoLimit, Ct);

        await secrets.SetAsync(Addon, "api-token", "hunter2", Reverse, Ct);
        await secrets.SetAsync(Addon, "api-token", "hunter3", Reverse, Ct);
        var read = await secrets.GetAsync(Addon, "api-token", Reverse, Ct);
        var foreign = await secrets.GetAsync(Other, "api-token", Reverse, Ct);
        var listed = await s.Store.ListAsync(db, Addon, AddonStoreScope.Global, "", null, 10, Ct);
        var total = await AddonStoreService.TotalCharsAsync(db, Addon, Ct);
        await using var raw = s.Contexts.CreateDbContext();
        var row = await raw.AddonData.AsNoTracking().SingleAsync(d => d.Key == "$secret:api-token", Ct);
        var removed = await secrets.DeleteAsync(Addon, "api-token", Ct);
        var afterDelete = await secrets.GetAsync(Addon, "api-token", Reverse, Ct);

        Assert.Equal(("hunter3", (string?)null), (read, foreign));
        Assert.Equal(["plain"], listed.Entries.Select(e => e.Key));
        Assert.Equal(1, total);
        Assert.Equal((Addon, AddonDataScope.Global, "\"enc:3retnuh\""), (row.AddonId, row.Scope, row.Value));
        Assert.Equal((true, (string?)null), (removed, afterDelete));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => s.Store.SetAsync(db, Addon, AddonStoreScope.Global, "$secret:api-token", "1", null, NoLimit, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_write_inside_a_rolled_back_core_transaction_leaves_nothing(DatabaseKind kind)
    {
        using var s = await SetupAsync(kind);
        await using (var db = s.Contexts.CreateDbContext())
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            Assert.Equal(AddonStoreStatus.Ok, (await s.Store.SetAsync(db, Addon, AddonStoreScope.Item(s.Item), "k", "1", null, NoLimit, Ct)).Status);
            Assert.Equal(AddonStoreStatus.Conflict, (await s.Store.SetAsync(db, Addon, AddonStoreScope.Item(s.Item), "k", "2", AddonStoreService.ExpectAbsent, NoLimit, Ct)).Status);
            Assert.Equal("1", (await s.Store.GetAsync(db, Addon, AddonStoreScope.Item(s.Item), "k", Ct)).Entry!.Value);
            await transaction.RollbackAsync(Ct);
        }

        await using var check = s.Contexts.CreateDbContext();
        Assert.False(await check.AddonData.AnyAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Upgrade_runs_once_in_one_transaction_and_stores_the_new_schema_version(DatabaseKind kind)
    {
        using var s = await SetupAsync(kind);
        await using (var db = s.Contexts.CreateDbContext())
        {
            db.AddonStates.AddRange(State(Addon, 1), State(Other, 0));
            await db.SaveChangesAsync(Ct);
        }
        var runner = new AddonStoreUpgradeRunner(s.Contexts, s.Time);
        var calls = new List<(int From, int To)>();

        var upgraded = await runner.RunAsync(Addon, 1, 3, async (db, from, to, ct) =>
        {
            calls.Add((from, to));
            await s.Store.SetAsync(db, Addon, AddonStoreScope.Global, "migrated", "true", null, NoLimit, ct);
        }, Ct);
        var stored = await runner.RunAsync(Other, 0, 2, null, Ct);
        var again = await runner.RunAsync(Addon, 3, 3, (_, _, _, _) => throw new InvalidOperationException("must not run"), Ct);

        Assert.Equal((AddonStoreUpgradeOutcome.Upgraded, AddonStoreUpgradeOutcome.Stored, AddonStoreUpgradeOutcome.Unchanged), (upgraded, stored, again));
        Assert.Equal([(1, 3)], calls);
        await using var check = s.Contexts.CreateDbContext();
        var states = await check.AddonStates.OrderBy(a => a.AddonId).Select(a => new { a.AddonId, a.StoreSchemaVersion }).ToListAsync(Ct);
        Assert.Equal([(Addon, 3), (Other, 2)], states.Select(a => (a.AddonId, a.StoreSchemaVersion)));
        Assert.Equal(["migrated"], await check.AddonData.Select(d => d.Key).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failing_upgrade_rolls_back_its_writes_and_keeps_the_schema_version(DatabaseKind kind)
    {
        using var s = await SetupAsync(kind);
        await using (var db = s.Contexts.CreateDbContext())
        {
            db.AddonStates.Add(State(Addon, 1));
            await db.SaveChangesAsync(Ct);
        }
        var runner = new AddonStoreUpgradeRunner(s.Contexts, s.Time);

        var failure = await Assert.ThrowsAsync<AddonFailureException>(() => runner.RunAsync(Addon, 1, 2, async (db, _, _, ct) =>
        {
            await s.Store.SetAsync(db, Addon, AddonStoreScope.Global, "half", "true", null, NoLimit, ct);
            throw new InvalidOperationException("upgrade broke");
        }, Ct));

        Assert.Equal((Addon, "upgrade broke"), (failure.AddonId, failure.InnerException!.Message));
        await using var check = s.Contexts.CreateDbContext();
        Assert.Equal(1, (await check.AddonStates.SingleAsync(Ct)).StoreSchemaVersion);
        Assert.False(await check.AddonData.AnyAsync(Ct));
    }

    private static AddonState State(string addonId, int storeSchemaVersion) => new()
    {
        AddonId = addonId, InstalledVersion = "1.0.0", Enabled = true, StoreSchemaVersion = storeSchemaVersion, CreatedAt = T0, UpdatedAt = T0,
    };
}
