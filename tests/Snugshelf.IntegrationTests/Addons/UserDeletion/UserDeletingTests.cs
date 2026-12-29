using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.Data.Addons;
using Snugshelf.Data.Users;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Http;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Tests;
using AddonStoreStatus = Snugshelf.Addons.Abstractions.Store.AddonStoreStatus;

namespace Snugshelf.IntegrationTests.Addons.UserDeletion;

/// <summary>
/// <c>OnUserDeleting</c> (work package m8-addon-host-services scope 9): the callback reads the user's data before it goes, its
/// action runs once after the commit, and a failing callback is undone without stopping the deletion. Both providers.
/// </summary>
public sealed class UserDeletingTests(PostgresFixture postgres)
{
    private const string Id = LoaderContributionTests.AddonId;

    private static readonly TimeSpan CallbackLimit = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan ActionLimit = TimeSpan.FromSeconds(30);

    private static readonly IPAddress Client = IPAddress.Parse("203.0.113.9");

    private static readonly (bool, int, int, Guid) Deleted = (false, 0, 0, SystemUsers.DeletedId);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<DatabaseKind, string, string> Failures
    {
        get
        {
            var data = new TheoryData<DatabaseKind, string, string>();
            foreach (var kind in new[] { DatabaseKind.Postgres, DatabaseKind.Sqlite })
            {
                data.Add(kind, LeavingCaseAddon.Throw, "InvalidDataException: the callback throws on request");
                data.Add(kind, LeavingCaseAddon.Statement,
                    kind == DatabaseKind.Postgres ? "PostgresException: 22021" : "InvalidDataException: the statement failed");
                data.Add(kind, LeavingCaseAddon.Unbound, "InvalidOperationException: This service writes outside the open transaction");
                data.Add(kind, LeavingCaseAddon.Slow, "TimeoutException: ");
            }
            return data;
        }
    }

    private sealed class Scene(ItemHost host, HeldClock clock) : IAsyncDisposable
    {
        public ItemHost Host => host;

        public HeldClock Clock => clock;

        public Guid UserId { get; private set; }

        public Guid MarkId { get; private set; }

        public LoadedAddon? Addon => host.Host.Services.GetRequiredService<AddonRegistry>().Find(Id);

        public AddonLifecycleCallbacks Callbacks => (AddonLifecycleCallbacks)host.Host.Services.GetRequiredService<IAddonLifecycleCallbacks>();

        /// <summary>A new user with a device, a reset code, a locked keep mark, and a note and (while the addon is loaded) a token of the addon.</summary>
        public async Task SeedAsync()
        {
            UserId = await host.AddUserAsync();
            var library = await host.CreateLibraryAsync("Movies " + UserId, ItemHost.Movies, host.Folder("movies-" + UserId));
            var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Kept");
            var now = DateTimeOffset.UtcNow;
            var mark = new KeepMark { ItemId = movie.Id, UserId = UserId, Locked = true, CreatedAt = now };
            MarkId = mark.Id;
            await using var db = await host.ContextAsync();
            db.Devices.Add(new Device { UserId = UserId, Name = "tv", Platform = "web", CreatedAt = now, LastSeenAt = now });
            db.PasswordResetCodes.Add(new PasswordResetCode { UserId = UserId, CodeHash = UserId.ToString(), CreatedAt = now, ExpiresAt = now.AddDays(1) });
            db.KeepMarks.Add(mark);
            db.AddonData.Add(AddonData.Create(Id, AddonDataScope.User, LeavingCaseAddon.NoteRow, "\"my note\"", now, userId: UserId));
            await db.SaveChangesAsync(Ct);
            if (Addon is { } addon)
                Assert.True(await addon.Services.GetRequiredService<IAddonSecrets>().SetForUserAsync(UserId, LeavingCaseAddon.Token, "refresh-token", Ct));
        }

        public async Task SetAsync(string row, string value) =>
            Assert.Equal(AddonStoreStatus.Ok,
                (await Addon!.Store.SetAsync(AddonStoreTarget.Global(), row, JsonSerializer.SerializeToElement(value), cancellationToken: Ct)).Status);

        public async Task<HttpResponseMessage> DeleteAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/users/{UserId}");
            request.Headers.Authorization = TestAuth.Admin(host.AdminId);
            ClientAddressFilter.SetOn(request, Client);
            return await host.Client.SendAsync(request, Ct);
        }

        /// <summary>The addon's rows but the switches: name and value of the global ones, the name alone for a user's.</summary>
        public async Task<List<string>> RowsAsync()
        {
            await using var db = await host.ContextAsync();
            var rows = await db.AddonData.AsNoTracking()
                .Where(d => d.AddonId == Id && d.Key != LeavingCaseAddon.ModeRow && d.Key != VetoCaseAddon.VetoRow).ToListAsync(Ct);
            return [.. rows.Select(d => d.UserId is null ? $"{d.Key}={JsonNode.Parse(d.Value)!.ToJsonString()}" : d.Key).Order(StringComparer.Ordinal)];
        }

        /// <summary>Whether the user exists, the number of devices and reset codes, and the owner of the locked keep mark.</summary>
        public async Task<(bool User, int Devices, int Codes, Guid MarkOwner)> CoreAsync()
        {
            await using var db = await host.ContextAsync();
            return (await db.Users.AnyAsync(u => u.Id == UserId, Ct), await db.Devices.CountAsync(d => d.UserId == UserId, Ct),
                await db.PasswordResetCodes.CountAsync(c => c.UserId == UserId, Ct), (await db.KeepMarks.SingleAsync(k => k.Id == MarkId, Ct)).UserId);
        }

        public ValueTask DisposeAsync() => host.DisposeAsync();
    }

    private async Task<Scene> StartAsync(DatabaseKind kind, Type addon, bool enabled = true)
    {
        var (db, _) = await LoaderContributionTests.InstallCaseAsync(postgres, kind, addon,
            new JsonObject { ["auditKinds"] = new JsonArray(LeavingCaseAddon.Audit) }, new Dictionary<string, string>(), ">=1.8 <2");
        if (!enabled)
        {
            await using var context = db.CreateContexts().CreateDbContext();
            await context.AddonStates.Where(a => a.AddonId == Id).ExecuteUpdateAsync(u => u.SetProperty(a => a.Enabled, false), Ct);
        }
        var clock = new HeldClock(CallbackLimit, ActionLimit, LeavingCaseAddon.Forever);
        var host = await AddonFixtures.StartAsync(db, s =>
        {
            s.AddSingleton<TimeProvider>(clock);
            ClientAddressFilter.AddHeaderOnlyTo(s);
        }, ("Library:FileWatcher", "false"));
        var scene = new Scene(host, clock);
        Assert.True(scene.Addon is not null == enabled, host.Host.Messages);
        await scene.SeedAsync();
        return scene;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_callback_reads_the_users_data_and_its_action_runs_once_after_the_commit_without_the_request(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, typeof(LeavingCaseAddon));

        var response = await scene.DeleteAsync();
        await scene.Callbacks.LastAfterCommit.WaitAsync(Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(Deleted, await scene.CoreAsync());
        Assert.Equal(["after=[\"refresh-token\"]", "seen=\"refresh-token my note\""], await scene.RowsAsync());
        await using var db = await scene.Host.ContextAsync();
        var audit = SecurityAuditKind.From(Id + ":" + LeavingCaseAddon.Audit);
        Assert.Null((await db.SecurityAudits.SingleAsync(a => a.Kind == audit, Ct)).Ip);
        Assert.Equal(Client.ToString(), (await db.SecurityAudits.SingleAsync(a => a.Kind == SecurityAuditKind.UserDeleted, Ct)).Ip);
        Assert.Empty(await scene.Host.NoticesAsync(AddonErrors.HandlerFailed));
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task A_failing_callback_is_undone_and_reported_and_the_deletion_goes_on(DatabaseKind kind, string mode, string expected)
    {
        await using var scene = await StartAsync(kind, typeof(LeavingCaseAddon));
        await scene.SetAsync(LeavingCaseAddon.ModeRow, mode);

        var deleting = scene.DeleteAsync();
        if (mode == LeavingCaseAddon.Slow)
        {
            await Task.WhenAny(scene.Clock.Created(LeavingCaseAddon.Forever), deleting).WaitAsync(Ct);
            scene.Clock.Fire(CallbackLimit);
        }
        var response = await deleting;
        var notice = await RegistryEventTests.WaitForNoticeAsync(scene.Host, AddonErrors.HandlerFailed);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(Deleted, await scene.CoreAsync());
        Assert.Equal([], await scene.RowsAsync());
        Assert.Same(Task.CompletedTask, scene.Callbacks.LastAfterCommit);
        Assert.Equal((Id, 1), (notice.Scope, notice.Count));
        Assert.Contains(expected, notice.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Could not raise the failure notice", scene.Host.Host.Messages, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_rolled_back_deletion_runs_no_action_and_leaves_no_notice(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, typeof(VetoCaseAddon));
        await scene.SetAsync(VetoCaseAddon.VetoRow, "on");

        var refused = await scene.DeleteAsync();
        var (core, rows) = (await scene.CoreAsync(), await scene.RowsAsync());
        await scene.SetAsync(LeavingCaseAddon.ModeRow, LeavingCaseAddon.Throw);
        var refusedAgain = await scene.DeleteAsync();
        var noticesAfterRefusals = await scene.Host.NoticesAsync(AddonErrors.HandlerFailed);
        var started = scene.Callbacks.LastAfterCommit;
        await scene.Addon!.Store.DeleteAsync(AddonStoreTarget.Global(), VetoCaseAddon.VetoRow, cancellationToken: Ct);
        var deleted = await scene.DeleteAsync();
        var notice = await RegistryEventTests.WaitForNoticeAsync(scene.Host, AddonErrors.HandlerFailed);

        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.Conflict, HttpStatusCode.NoContent),
            (refused.StatusCode, refusedAgain.StatusCode, deleted.StatusCode));
        Assert.Equal((true, 1, 1, scene.UserId), core);
        Assert.Equal(["$secret:token", "note"], rows);
        Assert.Same(Task.CompletedTask, started);
        Assert.Empty(noticesAfterRefusals);
        // The refused deletions did not use up the hourly notice.
        Assert.Equal((Id, 1), (notice.Scope, notice.Count));
        Assert.Equal(Deleted, await scene.CoreAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_throwing_action_and_one_beyond_its_limit_are_reported_after_the_deletion(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, typeof(LeavingCaseAddon));
        await scene.SetAsync(LeavingCaseAddon.ModeRow, LeavingCaseAddon.AfterSlow);

        var slow = await scene.DeleteAsync();
        await scene.Clock.Created(LeavingCaseAddon.Forever).WaitAsync(Ct);
        var endedEarly = scene.Callbacks.LastAfterCommit.IsCompleted;
        scene.Clock.Fire(ActionLimit);
        await scene.Callbacks.LastAfterCommit.WaitAsync(Ct);
        var notice = await RegistryEventTests.WaitForNoticeAsync(scene.Host, AddonErrors.HandlerFailed);
        var coreAfterSlow = await scene.CoreAsync();
        await scene.SeedAsync();
        await scene.SetAsync(LeavingCaseAddon.ModeRow, LeavingCaseAddon.AfterThrow);
        var throwing = await scene.DeleteAsync();
        await scene.Callbacks.LastAfterCommit.WaitAsync(Ct);

        Assert.False(endedEarly);
        Assert.Equal((HttpStatusCode.NoContent, Deleted), (slow.StatusCode, coreAfterSlow));
        Assert.Contains("work after a user deletion: TimeoutException", notice.Message, StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode.NoContent, Deleted), (throwing.StatusCode, await scene.CoreAsync()));
        Assert.Single(scene.Host.Host.Logs.Events, e => e.Exception is InvalidDataException { Message: "the action throws on request" });
        Assert.Equal(["after=[\"refresh-token\",\"refresh-token\"]", "seen=\"refresh-token my note\""], await scene.RowsAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_the_addon_loaded_the_rows_go_without_the_callback(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, typeof(LeavingCaseAddon), enabled: false);
        var before = await scene.RowsAsync();

        var response = await scene.DeleteAsync();

        Assert.Equal(["note"], before);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(Deleted, await scene.CoreAsync());
        Assert.Equal([], await scene.RowsAsync());
        Assert.Same(Task.CompletedTask, scene.Callbacks.LastAfterCommit);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_addon_disabled_at_runtime_gets_the_callback_until_the_restart(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, typeof(LeavingCaseAddon));
        Assert.Equal(HttpStatusCode.OK, (await scene.Host.SendAsync(HttpMethod.Put, $"/addons/{Id}/enabled", new { enabled = false })).StatusCode);

        var response = await scene.DeleteAsync();
        await scene.Callbacks.LastAfterCommit.WaitAsync(Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(Deleted, await scene.CoreAsync());
        Assert.Equal(["after=[\"refresh-token\"]", "seen=\"refresh-token my note\""], await scene.RowsAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unsaved_changes_of_earlier_steps_survive_the_rollback_of_a_callback(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, typeof(LeavingCaseAddon));
        await scene.SetAsync(LeavingCaseAddon.ModeRow, LeavingCaseAddon.Throw);
        await using var db = await scene.Host.ContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        var mark = await db.KeepMarks.SingleAsync(k => k.Id == scene.MarkId, Ct);
        mark.UserId = SystemUsers.DeletedId;
        db.Devices.RemoveRange(await db.Devices.Where(d => d.UserId == scene.UserId).ToListAsync(Ct));
        var context = new UserDeletionContext(scene.UserId, scene.Host.AdminId, false,
            scene.Host.Host.Services.GetRequiredService<IPseudonymizer>(), DateTimeOffset.UtcNow);

        await Assert.Single(scene.Callbacks.Callbacks, c => c.AddonId != AddonFixtures.YouTubeId).OnUserDeletingAsync(db, context, Ct);
        var tracked = db.ChangeTracker.Entries().Select(e => e.Entity).ToList();
        mark.Reason = "changed after the callback";
        await db.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);

        Assert.Equal([mark], tracked);
        Assert.Single(context.AfterCommit);
        Assert.Equal((true, 0, 1, SystemUsers.DeletedId), await scene.CoreAsync());
        await using var check = await scene.Host.ContextAsync();
        Assert.Equal("changed after the callback", (await check.KeepMarks.SingleAsync(k => k.Id == scene.MarkId, Ct)).Reason);
        Assert.Equal(["$secret:token", "note"], await scene.RowsAsync());
    }

    [Fact]
    public async Task A_callback_that_hides_a_failed_statement_counts_as_failed_on_Postgres()
    {
        await using var scene = await StartAsync(DatabaseKind.Postgres, typeof(LeavingCaseAddon));
        await scene.SetAsync(LeavingCaseAddon.ModeRow, LeavingCaseAddon.HiddenStatement);

        var response = await scene.DeleteAsync();
        var notice = await RegistryEventTests.WaitForNoticeAsync(scene.Host, AddonErrors.HandlerFailed);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(Deleted, await scene.CoreAsync());
        Assert.Equal([], await scene.RowsAsync());
        Assert.Same(Task.CompletedTask, scene.Callbacks.LastAfterCommit);
        Assert.Contains("25P02", notice.Message, StringComparison.Ordinal);
    }
}
