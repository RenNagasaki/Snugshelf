using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// Schema of the M8 wave 1 step (D160, migration <c>AddM8Wave1Schema</c>): addon store uniqueness and scope checks,
/// its lifecycle in purge, library deletion, merge and user deletion, the user block table, the new columns, the
/// widened audit kind and the way back. Both providers.
/// </summary>
public sealed class AddonSchemaTests(PostgresFixture postgres)
{
    private const string Migration = "_AddM8Wave1Schema";
    private const string Addon = "org.example.audiobooks";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static async Task<(TestDatabase Db, SnugshelfDbContextFactory Contexts)> MigratedAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        return (db, db.CreateContexts());
    }

    private static User NewUser(string name) => new() { Name = name, NameKey = name.ToUpperInvariant(), CreatedAt = T0 };

    private static AddonData Row(AddonDataScope scope, string key, Guid? library = null, Guid? item = null, Guid? user = null, string addon = Addon) =>
        AddonData.Create(addon, scope, key, "{\"v\":1}", T0, library, item, user);

    private static async Task<Guid> AddLibraryAsync(SnugshelfDbContext db)
    {
        var library = new Library { Name = "Books" + Guid.NewGuid().ToString("N")[..6], Type = VideoTypeNames.Movies, CreatedAt = T0 };
        db.Libraries.Add(library);
        await db.SaveChangesAsync(Ct);
        return library.Id;
    }

    private static async Task<Guid> AddItemAsync(SnugshelfDbContext db, Guid libraryId, string title)
    {
        var item = new Item
        {
            LibraryId = libraryId, Kind = VideoKinds.Movie, Title = title, SortTitle = title, AddedAt = T0, AddedAtSource = AddedAtSource.Scan,
            CreatedAt = T0, UpdatedAt = T0,
        };
        db.Items.Add(item);
        await db.SaveChangesAsync(Ct);
        return item.Id;
    }

    private static Task<bool> SavesAsync(SnugshelfDbContextFactory contexts, Action<SnugshelfDbContext> add) =>
        SavesAsync(() => Task.FromResult(contexts.CreateDbContext()), add);

    private static Task<bool> SavesAsync(ItemHost host, Action<SnugshelfDbContext> add) => SavesAsync(host.ContextAsync, add);

    private static async Task<bool> SavesAsync(Func<Task<SnugshelfDbContext>> open, Action<SnugshelfDbContext> add)
    {
        await using var db = await open();
        add(db);
        try
        {
            await db.SaveChangesAsync(Ct);
            return true;
        }
        catch (DbUpdateException)
        {
            return false;
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Store_rows_are_unique_per_addon_scope_ids_and_key(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        Guid library, item, other;
        var user = NewUser("anna");
        await using (var db = contexts.CreateDbContext())
        {
            db.Users.Add(user);
            library = await AddLibraryAsync(db);
            item = await AddItemAsync(db, library, "One");
            other = await AddItemAsync(db, library, "Two");
            db.AddonData.AddRange(
                Row(AddonDataScope.Global, "k"),
                Row(AddonDataScope.Library, "k", library: library),
                Row(AddonDataScope.Item, "k", item: item),
                Row(AddonDataScope.User, "k", user: user.Id),
                Row(AddonDataScope.UserItem, "k", item: item, user: user.Id));
            await db.SaveChangesAsync(Ct);
        }

        var duplicates = new[]
        {
            Row(AddonDataScope.Global, "k"),
            Row(AddonDataScope.Library, "k", library: library),
            Row(AddonDataScope.Item, "k", item: item),
            Row(AddonDataScope.User, "k", user: user.Id),
            Row(AddonDataScope.UserItem, "k", item: item, user: user.Id),
        };
        var refused = new List<bool>();
        foreach (var duplicate in duplicates)
            refused.Add(!await SavesAsync(contexts, db => db.AddonData.Add(duplicate)));

        var accepted = await SavesAsync(contexts, db => db.AddonData.AddRange(
            Row(AddonDataScope.Global, "k", addon: "org.example.other"),
            Row(AddonDataScope.Global, "k2"),
            Row(AddonDataScope.Item, "k", item: other),
            Row(AddonDataScope.UserItem, "k", item: other, user: user.Id)));

        Assert.Equal([true, true, true, true, true], refused);
        Assert.True(accepted);
        await using var check = contexts.CreateDbContext();
        Assert.Equal(9, await check.AddonData.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Database_refuses_ids_that_do_not_match_the_scope_and_an_upper_case_addon_id(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var user = NewUser("anna");
        Guid library, item;
        await using (var db = contexts.CreateDbContext())
        {
            db.Users.Add(user);
            library = await AddLibraryAsync(db);
            item = await AddItemAsync(db, library, "One");
        }

        AddonData Raw(AddonDataScope scope, Guid? l, Guid? i, Guid? u) =>
            new() { AddonId = Addon, Scope = scope, Key = "k", Value = "{}", UpdatedAt = T0, LibraryId = l, ItemId = i, UserId = u };

        var results = new List<bool>
        {
            await SavesAsync(contexts, db => db.AddonData.Add(Raw(AddonDataScope.Global, null, null, user.Id))),
            await SavesAsync(contexts, db => db.AddonData.Add(Raw(AddonDataScope.Library, null, null, null))),
            await SavesAsync(contexts, db => db.AddonData.Add(Raw(AddonDataScope.Item, library, item, null))),
            await SavesAsync(contexts, db => db.AddonData.Add(Raw(AddonDataScope.User, null, item, user.Id))),
            await SavesAsync(contexts, db => db.AddonData.Add(Raw(AddonDataScope.UserItem, null, null, user.Id))),
            await SavesAsync(contexts, db => db.AddonStates.Add(new AddonState { AddonId = "Org.Example.Books", InstalledVersion = "1.0.0", CreatedAt = T0, UpdatedAt = T0 })),
            await SavesAsync(contexts, db => db.AddonData.Add(Raw(AddonDataScope.UserItem, null, item, user.Id))),
            await SavesAsync(contexts, db => db.AddonStates.Add(new AddonState { AddonId = "org.example.books", InstalledVersion = "1.0.0", CreatedAt = T0, UpdatedAt = T0 })),
        };

        Assert.Equal([false, false, false, false, false, false, true, true], results);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Purging_a_series_removes_the_store_rows_of_the_series_its_seasons_and_episodes(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var show = await host.AddItemAsync(library.Id, VideoKinds.Show, "Show", removedAt: DateTimeOffset.UtcNow);
        var season = await host.AddItemAsync(library.Id, VideoKinds.Season, "Season 1", parentId: show.Id, index: 1);
        var episode = await host.AddItemAsync(library.Id, VideoKinds.Episode, "Pilot", parentId: season.Id, index: 1);
        var kept = await host.AddItemAsync(library.Id, VideoKinds.Show, "Kept");
        var user = await host.AddUserAsync();
        await using (var db = await host.ContextAsync())
        {
            db.AddonData.AddRange(
                Row(AddonDataScope.Item, "show", item: show.Id),
                Row(AddonDataScope.Item, "season", item: season.Id),
                Row(AddonDataScope.UserItem, "episode", item: episode.Id, user: user),
                Row(AddonDataScope.Item, "kept", item: kept.Id),
                Row(AddonDataScope.Library, "library", library: library.Id),
                Row(AddonDataScope.User, "user", user: user));
            await db.SaveChangesAsync(Ct);
        }

        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/items/{show.Id}?purge=true"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);

        await using var check = await host.ContextAsync();
        Assert.Equal(["kept", "library", "user"], await check.AddonData.OrderBy(d => d.Key).Select(d => d.Key).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_library_removes_its_item_and_library_rows_only(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var other = await host.CreateLibraryAsync("Other", ItemHost.Movies, host.Folder("other"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Movie");
        var elsewhere = await host.AddItemAsync(other.Id, VideoKinds.Movie, "Elsewhere");
        var user = await host.AddUserAsync();
        await using (var db = await host.ContextAsync())
        {
            db.AddonData.AddRange(
                Row(AddonDataScope.Item, "movie", item: movie.Id),
                Row(AddonDataScope.UserItem, "movie-user", item: movie.Id, user: user),
                Row(AddonDataScope.Library, "library", library: library.Id),
                Row(AddonDataScope.Item, "elsewhere", item: elsewhere.Id),
                Row(AddonDataScope.Library, "other-library", library: other.Id),
                Row(AddonDataScope.Global, "global"));
            await db.SaveChangesAsync(Ct);
        }

        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/libraries/{library.Id}"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);

        await using var check = await host.ContextAsync();
        Assert.Equal(["elsewhere", "global", "other-library"], await check.AddonData.OrderBy(d => d.Key).Select(d => d.Key).ToListAsync(Ct));
        Assert.False(await check.Libraries.AnyAsync(l => l.Id == library.Id, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Merge_keeps_the_target_row_on_a_clash_and_moves_the_other_rows(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var from = await host.AddItemAsync(library.Id, VideoKinds.Movie, "From");
        var into = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Into");
        var anna = await host.AddUserAsync();
        var bert = await host.AddUserAsync();
        var sourceClash = Row(AddonDataScope.Item, "rating", item: from.Id);
        var targetClash = Row(AddonDataScope.Item, "rating", item: into.Id);
        var sourceUserClash = Row(AddonDataScope.UserItem, "progress", item: from.Id, user: anna);
        var targetUserClash = Row(AddonDataScope.UserItem, "progress", item: into.Id, user: anna);
        var movedItem = Row(AddonDataScope.Item, "chapters", item: from.Id);
        var movedUser = Row(AddonDataScope.UserItem, "progress", item: from.Id, user: bert);
        await using (var db = await host.ContextAsync())
        {
            db.AddonData.AddRange(sourceClash, targetClash, sourceUserClash, targetUserClash, movedItem, movedUser);
            await db.SaveChangesAsync(Ct);
        }

        var participants = host.Host.Services.GetServices<IItemMergeParticipant>().ToList();
        var merge = new ItemMerge(library.Id, [new ItemMergePair(from.Id, into.Id)], []);
        await using (var db = await host.ContextAsync())
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            foreach (var participant in participants)
            {
                Assert.Null(await participant.CheckAsync(db, merge, Ct));
                await participant.ApplyAsync(db, merge, Ct);
            }
            await db.SaveChangesAsync(Ct);
            await db.Items.Where(i => i.Id == from.Id).ExecuteDeleteAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        await using (var check = await host.ContextAsync())
        {
            var rows = await check.AddonData.Select(d => new { d.Id, d.ItemId }).ToListAsync(Ct);
            Assert.Equal(
                new[] { targetClash.Id, targetUserClash.Id, movedItem.Id, movedUser.Id }.Order().ToList(),
                rows.Select(r => r.Id).Order().ToList());
            Assert.All(rows, r => Assert.Equal(into.Id, r.ItemId));
        }

        var duplicateAfterMove = await SavesAsync(host, db => db.AddonData.Add(Row(AddonDataScope.UserItem, "progress", item: into.Id, user: bert)));
        Assert.False(duplicateAfterMove);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task User_deletion_removes_store_rows_and_blocks_and_nulls_the_installer(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Movie");
        var gone = await host.AddUserAsync();
        var other = await host.AddUserAsync();
        var third = await host.AddUserAsync();
        var state = new AddonState { AddonId = Addon, InstalledVersion = "1.0.0", InstalledByUserId = gone, CreatedAt = T0, UpdatedAt = T0 };
        var keptBlock = new UserBlock { BlockerUserId = other, BlockedUserId = third, CreatedAt = T0 };
        await using (var db = await host.ContextAsync())
        {
            db.AddonStates.Add(state);
            db.AddonData.AddRange(
                Row(AddonDataScope.User, "gone", user: gone),
                Row(AddonDataScope.UserItem, "gone-item", item: movie.Id, user: gone),
                Row(AddonDataScope.User, "other", user: other),
                Row(AddonDataScope.Item, "item", item: movie.Id));
            db.UserBlocks.AddRange(
                new UserBlock { BlockerUserId = gone, BlockedUserId = other, CreatedAt = T0 },
                new UserBlock { BlockerUserId = other, BlockedUserId = gone, CreatedAt = T0 },
                keptBlock);
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/users/{gone}?purgeHistory=false")).StatusCode);

        await using var check = await host.ContextAsync();
        Assert.Equal(["item", "other"], await check.AddonData.OrderBy(d => d.Key).Select(d => d.Key).ToListAsync(Ct));
        Assert.Equal([keptBlock.Id], await check.UserBlocks.Select(b => b.Id).ToListAsync(Ct));
        var after = await check.AddonStates.AsNoTracking().SingleAsync(a => a.AddonId == Addon, Ct);
        Assert.Equal((Addon, (Guid?)null), (after.AddonId, after.InstalledByUserId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task User_block_refuses_a_duplicate_pair_and_a_self_block(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var anna = NewUser("anna");
        var bert = NewUser("bert");
        await using (var db = contexts.CreateDbContext())
        {
            db.Users.AddRange(anna, bert);
            db.UserBlocks.Add(new UserBlock { BlockerUserId = anna.Id, BlockedUserId = bert.Id, CreatedAt = T0 });
            await db.SaveChangesAsync(Ct);
        }

        var duplicate = await SavesAsync(contexts, db => db.UserBlocks.Add(new UserBlock { BlockerUserId = anna.Id, BlockedUserId = bert.Id, CreatedAt = T0 }));
        var self = await SavesAsync(contexts, db => db.UserBlocks.Add(new UserBlock { BlockerUserId = anna.Id, BlockedUserId = anna.Id, CreatedAt = T0 }));
        var reverse = await SavesAsync(contexts, db => db.UserBlocks.Add(new UserBlock { BlockerUserId = bert.Id, BlockedUserId = anna.Id, CreatedAt = T0 }));

        Assert.Equal((false, false, true), (duplicate, self, reverse));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task New_columns_and_tables_round_trip(DatabaseKind kind)
    {
        var (database, contexts) = await MigratedAsync(kind, postgres);
        using var _ = database;
        var anna = NewUser("anna");
        var hash = new string('a', ClientCatalogue.HashLength);
        var state = new AddonState
        {
            AddonId = Addon, InstalledVersion = "1.4.0", PendingVersion = "1.5.0", Enabled = true, Status = AddonStatus.Failed,
            Reason = "contract range", StoreSchemaVersion = 3, Names = "{\"en\":\"Audiobooks\"}", Publisher = "Example", License = "AGPL-3.0-or-later",
            CreatedAt = T0, UpdatedAt = T0,
        };
        await using (var db = contexts.CreateDbContext())
        {
            anna.Sections = "[{\"name\":\"Kids\"}]";
            db.Users.Add(anna);
            db.ClientCatalogues.Add(new ClientCatalogue { Hash = hash, Document = "{\"blocks\":[]}", CreatedAt = T0, LastUsedAt = T0 });
            db.AddonStates.Add(state);
            var settings = await db.ServerSettings.SingleAsync(Ct);
            settings.AdminContact = "admin@example.org";
            await db.SaveChangesAsync(Ct);
        }

        await using var check = contexts.CreateDbContext();
        Assert.Equal("[{\"name\":\"Kids\"}]", (await check.Users.AsNoTracking().SingleAsync(u => u.Id == anna.Id, Ct)).Sections);
        Assert.Equal("admin@example.org", (await check.ServerSettings.AsNoTracking().SingleAsync(Ct)).AdminContact);
        var catalogue = await check.ClientCatalogues.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((hash, "{\"blocks\":[]}", T0), (catalogue.Hash, catalogue.Document, catalogue.LastUsedAt));
        var stored = await check.AddonStates.AsNoTracking().SingleAsync(Ct);
        Assert.Equal(
            ("1.4.0", "1.5.0", true, AddonStatus.Failed, "contract range", 3, "{\"en\":\"Audiobooks\"}", "Example", "AGPL-3.0-or-later"),
            (stored.InstalledVersion, stored.PendingVersion, stored.Enabled, stored.Status, stored.Reason, stored.StoreSchemaVersion, stored.Names, stored.Publisher, stored.License));
        var statusColumn = await check.Database.SqlQueryRaw<string>("SELECT \"Status\" AS \"Value\" FROM \"AddonState\"").SingleAsync(Ct);
        Assert.Equal("failed", statusColumn);
    }

    [Fact]
    public async Task Postgres_audit_kind_column_takes_200_characters_and_refuses_201()
    {
        var (database, contexts) = await MigratedAsync(DatabaseKind.Postgres, postgres);
        using var _ = database;
        await using var db = contexts.CreateDbContext();
        var row = new SecurityAudit { Kind = SecurityAuditKind.Login, At = T0 };
        db.SecurityAudits.Add(row);
        await db.SaveChangesAsync(Ct);
        var model = db.Model.FindEntityType(typeof(SecurityAudit))!.FindProperty(nameof(SecurityAudit.Kind))!.GetMaxLength();

        await db.Database.ExecuteSqlRawAsync("UPDATE \"SecurityAudit\" SET \"Kind\" = {0}", [new string('k', 200)], Ct);
        var stored = await db.Database.SqlQueryRaw<int>("SELECT length(\"Kind\") AS \"Value\" FROM \"SecurityAudit\"").SingleAsync(Ct);
        var tooLong = await Record.ExceptionAsync(() => db.Database.ExecuteSqlRawAsync("UPDATE \"SecurityAudit\" SET \"Kind\" = {0}", [new string('k', 201)], Ct));

        Assert.Equal((200, 200), (model, stored));
        Assert.Equal("22001", Assert.IsType<Npgsql.PostgresException>(tooLong).SqlState);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Down_returns_to_the_previous_migration_and_up_again_keeping_audit_rows(DatabaseKind kind)
    {
        // Empty: the test walks the migration itself and needs a database without the template's later state.
        using var database = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        await using var db = contexts.CreateDbContext();
        var migrations = db.Database.GetMigrations().ToList();
        var before = migrations[migrations.FindIndex(m => m.EndsWith(Migration, StringComparison.Ordinal)) - 1];
        await db.GetService<IMigrator>().MigrateAsync(before, cancellationToken: Ct);
        var kind40 = new string('k', 40);
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"SecurityAudit\" (\"Id\", \"Kind\", \"Detail\", \"At\", \"Version\") VALUES ({0}, {1}, '{{}}', {2}, 0)",
            [Guid.CreateVersion7(), kind40, kind == DatabaseKind.Sqlite ? T0.UtcTicks : T0],
            Ct);

        await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        var afterUp = await db.Database.SqlQueryRaw<string>("SELECT \"Kind\" AS \"Value\" FROM \"SecurityAudit\"").SingleAsync(Ct);
        await db.GetService<IMigrator>().MigrateAsync(before, cancellationToken: Ct);
        var down = (await db.Database.GetAppliedMigrationsAsync(Ct)).ToList();
        var afterDown = await db.Database.SqlQueryRaw<string>("SELECT \"Kind\" AS \"Value\" FROM \"SecurityAudit\"").SingleAsync(Ct);
        await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        var up = (await db.Database.GetAppliedMigrationsAsync(Ct)).ToList();

        Assert.Equal((kind40, kind40), (afterUp, afterDown));
        Assert.Equal((before, migrations[^1]), (down[^1], up[^1]));
    }
}
