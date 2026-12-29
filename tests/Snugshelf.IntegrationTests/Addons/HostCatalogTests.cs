using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.Lifecycle;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.Backup.BackupTestSupport;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// Data side of the host catalogues of plan <c>m8-addon-loader</c> T2: the string-backed audit kind in queries and
/// housekeeping, the columns of migration <c>AddAddonLoaderColumns</c> and its way back, and <c>RestorePending</c> set by
/// the restore follow-up. Both providers.
/// </summary>
public sealed class HostCatalogTests(PostgresFixture postgres)
{
    private const string Migration = "_AddAddonLoaderColumns";
    private const string AddonKindText = "org.example.full:login-failed";

    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static AddonState State(string addonId, bool enabled = true) => new()
    {
        AddonId = addonId, InstalledVersion = "1.0.0", Enabled = enabled, Status = AddonStatus.Loaded, CreatedAt = T0, UpdatedAt = T0,
    };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Audit_kinds_are_stored_as_text_and_compared_in_queries(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var addonKind = SecurityAuditKind.From(AddonKindText);
        await using (var db = contexts.CreateDbContext())
        {
            db.SecurityAudits.AddRange(
                new SecurityAudit { Kind = SecurityAuditKind.LoginFailed, At = T0 },
                new SecurityAudit { Kind = addonKind, At = T0 },
                new SecurityAudit { Kind = SecurityAuditKind.AddonEnabled, At = T0 });
            await db.SaveChangesAsync(Ct);
        }

        await using var check = contexts.CreateDbContext();
        var raw = await check.Database.SqlQueryRaw<string>("SELECT \"Kind\" AS \"Value\" FROM \"SecurityAudit\"").ToListAsync(Ct);
        var byCore = await check.SecurityAudits.CountAsync(a => a.Kind == SecurityAuditKind.LoginFailed, Ct);
        var byAddon = await check.SecurityAudits.CountAsync(a => a.Kind == addonKind, Ct);
        var notCore = await check.SecurityAudits.CountAsync(a => a.Kind != SecurityAuditKind.LoginFailed, Ct);
        var read = await check.SecurityAudits.AsNoTracking().Select(a => a.Kind).ToListAsync(Ct);

        Assert.Equal(["AddonEnabled", "LoginFailed", AddonKindText], raw.Order(StringComparer.Ordinal));
        Assert.Equal((1, 1, 2), (byCore, byAddon, notCore));
        Assert.Equal(["AddonEnabled", "LoginFailed", AddonKindText], read.Select(k => k.Value).Order(StringComparer.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Housekeeping_removes_the_name_of_an_old_LoginFailed_and_leaves_an_addon_kind_row(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        const string Detail = "{\"count\":1,\"name\":\"bob\"}";
        var loginFailed = new SecurityAudit { Kind = SecurityAuditKind.LoginFailed, Detail = Detail, At = T0 };
        var addon = new SecurityAudit { Kind = SecurityAuditKind.From(AddonKindText), Detail = Detail, At = T0 };
        await using (var db = contexts.CreateDbContext())
        {
            db.SecurityAudits.AddRange(loginFailed, addon);
            await db.SaveChangesAsync(Ct);
        }

        var step = new SecurityAuditIpTruncationStep(new SnugshelfSettings(), new HousekeepingOptions());
        HousekeepingStepResult result;
        await using (var db = contexts.CreateDbContext())
        {
            result = await step.RunAsync(db, new HousekeepingContext(T0.AddDays(60)), Ct);
            await db.SaveChangesAsync(Ct);
        }

        await using var check = contexts.CreateDbContext();
        var rows = await check.SecurityAudits.AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Detail, Ct);
        Assert.Equal(1, result.Deleted);
        Assert.Equal("{\"count\":1}", rows[loginFailed.Id]);
        Assert.Equal(Detail, rows[addon.Id]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Wider_job_kind_and_notice_code_and_RestorePending_round_trip(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var jobKind = "org." + new string('a', 96) + ":" + new string('b', 99);
        var code = new string('c', 200);
        await using (var db = contexts.CreateDbContext())
        {
            db.Jobs.Add(new Job { Kind = jobKind, State = JobState.Succeeded, CreatedAt = T0 });
            db.AdminNotices.Add(new AdminNotice { Code = code, Message = "m", CreatedAt = T0, LastSeenAt = T0 });
            var state = State("org.example.full");
            state.RestorePending = true;
            db.AddonStates.Add(state);
            await db.SaveChangesAsync(Ct);
        }

        await using var check = contexts.CreateDbContext();
        Assert.Equal((200, 200), (jobKind.Length, code.Length));
        Assert.Equal(jobKind, (await check.Jobs.AsNoTracking().SingleAsync(Ct)).Kind);
        Assert.Equal(code, (await check.AdminNotices.AsNoTracking().SingleAsync(n => n.Code == code, Ct)).Code);
        Assert.True((await check.AddonStates.AsNoTracking().SingleAsync(Ct)).RestorePending);
        if (kind == DatabaseKind.Postgres)
        {
            var tooLong = await Record.ExceptionAsync(() =>
                check.Database.ExecuteSqlRawAsync("UPDATE \"Job\" SET \"Kind\" = {0}", [new string('k', 201)], Ct));
            Assert.Equal("22001", Assert.IsType<Npgsql.PostgresException>(tooLong).SqlState);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Down_returns_to_the_previous_migration_keeping_addon_rows_and_up_again_starts_with_RestorePending_false(DatabaseKind kind)
    {
        // Empty: the test walks the migration itself and needs a database without the template's later state.
        using var database = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        await using var db = contexts.CreateDbContext();
        var migrations = db.Database.GetMigrations().ToList();
        var before = migrations[migrations.FindIndex(m => m.EndsWith(Migration, StringComparison.Ordinal)) - 1];
        await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        var state = State("org.example.full");
        state.RestorePending = true;
        db.AddonStates.Add(state);
        db.Jobs.Add(new Job { Kind = "scan", State = JobState.Succeeded, CreatedAt = T0 });
        await db.SaveChangesAsync(Ct);

        await db.GetService<IMigrator>().MigrateAsync(before, cancellationToken: Ct);
        var down = (await db.Database.GetAppliedMigrationsAsync(Ct)).ToList();
        var idsAfterDown = await db.Database.SqlQueryRaw<string>("SELECT \"AddonId\" AS \"Value\" FROM \"AddonState\"").ToListAsync(Ct);
        var jobsAfterDown = await db.Database.SqlQueryRaw<string>("SELECT \"Kind\" AS \"Value\" FROM \"Job\"").ToListAsync(Ct);
        await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        var up = (await db.Database.GetAppliedMigrationsAsync(Ct)).ToList();

        await using var check = contexts.CreateDbContext();
        Assert.Equal((before, migrations[^1]), (down[^1], up[^1]));
        Assert.Equal(["org.example.full"], idsAfterDown);
        Assert.Equal(["scan"], jobsAfterDown);
        Assert.False((await check.AddonStates.AsNoTracking().SingleAsync(Ct)).RestorePending);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_restore_runs_the_steps_of_loaded_addons_once_and_marks_every_other_addon_RestorePending(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await using (await StartOkAsync(db))
        {
        }
        var contexts = db.CreateContexts();
        await using (var context = contexts.CreateDbContext())
        {
            context.AddonStates.AddRange(State("org.example.loaded"), State("org.example.gone"), State("org.example.off", enabled: false));
            await context.SaveChangesAsync(Ct);
        }
        var archive = await BackupAsync(db);
        await RestoreOkAsync(db, archive);
        var source = new LoadedAddons(["org.example.loaded"], new CountingStep("org.example.loaded:reindex"));

        await using (await StartOkWithAsync(db, s => s.AddSingleton<IAddonRestoreStepSource>(source)))
        {
        }
        await using (await StartOkWithAsync(db, s => s.AddSingleton<IAddonRestoreStepSource>(source)))
        {
        }

        await using var check = contexts.CreateDbContext();
        var pending = await check.AddonStates.AsNoTracking().OrderBy(a => a.AddonId).Select(a => new { a.AddonId, a.RestorePending }).ToListAsync(Ct);
        var audit = await check.SecurityAudits.AsNoTracking().SingleAsync(a => a.Kind == SecurityAuditKind.DatabaseRestored, Ct);
        var detail = JsonNode.Parse(audit.Detail)!;
        Assert.Equal(1, source.Step.Runs);
        Assert.Equal(
            [("org.example.gone", true), ("org.example.loaded", false), ("org.example.off", true), (AddonFixtures.VideoId, false), (AddonFixtures.YouTubeId, false)],
            pending.Select(p => (p.AddonId, p.RestorePending)));
        Assert.Equal((1, 2), ((int)detail["steps"]!["org.example.loaded:reindex"]!, (int)detail["restorePendingAddons"]!));
    }

    private sealed class LoadedAddons(IReadOnlyCollection<string> loaded, CountingStep step) : IAddonRestoreStepSource
    {
        public CountingStep Step => step;

        public IReadOnlyCollection<string> LoadedAddonIds => loaded;

        public IReadOnlyList<IRestoreFollowUpStep> Steps => [step];
    }

    private sealed class CountingStep(string name) : IRestoreFollowUpStep
    {
        public int Runs { get; private set; }

        public string Name => name;

        public int Order => 0;

        public Task<RestoreFollowUpStepResult> RunAsync(SnugshelfDbContext db, RestoreFollowUpContext context, CancellationToken cancellationToken)
        {
            Runs++;
            return Task.FromResult(new RestoreFollowUpStepResult(1));
        }
    }
}
