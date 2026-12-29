using Snugshelf.Core.Catalogue;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.Items;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Sqlite;
using Snugshelf.IntegrationTests.Addons;
using Npgsql;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Jobs.Housekeeping;

namespace Snugshelf.IntegrationTests.Housekeeping;

/// <summary>Job <c>housekeeping</c> mit den Fristen aus M0/M1 (D57, D63, D65, D66) auf beiden Providern.</summary>
public sealed class HousekeepingTests(PostgresFixture postgres)
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static User NewUser(string name) => new() { Name = name, NameKey = name, CreatedAt = DateTimeOffset.UtcNow };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Each_period_deletes_just_after_and_keeps_just_before(DatabaseKind kind)
    {
        await using var h = await HousekeepingHost.StartAsync(kind, postgres);
        var now = h.Now;
        var user = NewUser("viewer");
        var loggedOut = new Device { UserId = user.Id, Name = "old tv", Platform = "web", CreatedAt = now - TimeSpan.FromDays(200), LastSeenAt = now - TimeSpan.FromDays(90) - Minute };
        var stillLoggedIn = new Device { UserId = user.Id, Name = "phone", Platform = "ios", CreatedAt = now - TimeSpan.FromDays(200), LastSeenAt = now - TimeSpan.FromDays(90) - Minute };
        var recent = new Device { UserId = user.Id, Name = "laptop", Platform = "web", CreatedAt = now - TimeSpan.FromDays(100), LastSeenAt = now - TimeSpan.FromDays(90) + Minute };
        var ids = new Dictionary<string, Guid>();
        await h.SeedAsync(db =>
        {
            db.Users.Add(user);
            db.Devices.AddRange(loggedOut, stillLoggedIn, recent);

            // Bestätigte Hinweise: 90 Tage (fest), unbestätigte bleiben.
            AddNotice(db, "old", now - TimeSpan.FromDays(90) - Minute);
            AddNotice(db, "young", now - TimeSpan.FromDays(90) + Minute);
            AddNotice(db, "open", null);

            // Sicherheits-Audit: Audit:RetentionDays (180), IPs und versuchte Namen nach Audit:IpTruncateDays (30).
            db.SecurityAudits.Add(new SecurityAudit { Kind = SecurityAuditKind.Login, Ip = "198.51.100.1", At = now - TimeSpan.FromDays(180) - Minute });
            db.SecurityAudits.Add(Audit(ids, "kept-180", SecurityAuditKind.Login, "198.51.100.2", "{}", now - TimeSpan.FromDays(180) + Minute));
            db.SecurityAudits.Add(Audit(ids, "ipv4", SecurityAuditKind.LoginFailed, "203.0.113.77", "{\"count\":2,\"reason\":\"credentials\",\"name\":\"Mallory\"}", now - TimeSpan.FromDays(30) - Minute));
            db.SecurityAudits.Add(Audit(ids, "ipv6", SecurityAuditKind.Login, "2001:db8:abcd:1234::1", "{}", now - TimeSpan.FromDays(30) - Minute));
            db.SecurityAudits.Add(Audit(ids, "fresh", SecurityAuditKind.LoginFailed, "203.0.113.78", "{\"count\":1,\"reason\":\"credentials\",\"name\":\"Eve\"}", now - TimeSpan.FromDays(30) + Minute));

            // Refresh-Tokens erst nach ExpiresAt. Der Logout widerruft das Token des alten Geräts.
            db.RefreshTokens.Add(Token(loggedOut.Id, now + TimeSpan.FromDays(1), revoked: now - TimeSpan.FromDays(91)));
            db.RefreshTokens.Add(Token(stillLoggedIn.Id, now + Minute));
            db.RefreshTokens.Add(Token(recent.Id, now - Minute));

            // Codes und Einladungen: abgelaufen oder eingelöst, 30 Tage (fest).
            db.PasswordResetCodes.Add(new PasswordResetCode { UserId = user.Id, CodeHash = "r1", CreatedAt = now - TimeSpan.FromDays(40), ExpiresAt = now - TimeSpan.FromDays(30) - Minute });
            db.PasswordResetCodes.Add(new PasswordResetCode { UserId = user.Id, CodeHash = "r2", CreatedAt = now - TimeSpan.FromDays(40), ExpiresAt = now + TimeSpan.FromDays(1), UsedAt = now - TimeSpan.FromDays(30) - Minute });
            db.PasswordResetCodes.Add(Keep(ids, "reset", new PasswordResetCode { UserId = user.Id, CodeHash = "r3", CreatedAt = now - TimeSpan.FromDays(40), ExpiresAt = now - TimeSpan.FromDays(30) + Minute }));
            db.Invitations.Add(new Invitation { CodeHash = "i1", CreatedAt = now - TimeSpan.FromDays(40), ExpiresAt = now - TimeSpan.FromDays(30) - Minute });
            db.Invitations.Add(Keep(ids, "invite", new Invitation { CodeHash = "i2", CreatedAt = now - TimeSpan.FromDays(40), ExpiresAt = now - TimeSpan.FromDays(30) + Minute }));

            // Beendete Jobs nach Jobs:RetentionDays (30), laufende nie.
            db.Jobs.Add(new Job { Kind = JobKinds.Scan, State = JobState.Succeeded, CreatedAt = now - TimeSpan.FromDays(31), FinishedAt = now - TimeSpan.FromDays(30) - Minute });
            db.Jobs.Add(Keep(ids, "job", new Job { Kind = JobKinds.Scan, State = JobState.Failed, CreatedAt = now - TimeSpan.FromDays(31), FinishedAt = now - TimeSpan.FromDays(30) + Minute }));
            db.Jobs.Add(Keep(ids, "waiting", new Job { Kind = JobKinds.CleanupRun, State = JobState.WaitingForApproval, CreatedAt = now - TimeSpan.FromDays(60) }));
        });

        var job = await h.RunAsync(JobKinds.Housekeeping);

        Assert.Equal(JobState.Succeeded, job.State);
        var result = HousekeepingHost.Result(job);
        Assert.Equal(1, result["admin-notices"]);
        Assert.Equal(1, result["security-audit"]);
        // ipv4, ipv6 und die über 30 Tage alte Zeile kept-180.
        Assert.Equal(3, result["security-audit-ips"]);
        Assert.Equal(1, result["refresh-tokens"]);
        Assert.Equal(1, result["devices"]);
        Assert.Equal(2, result["password-reset-codes"]);
        Assert.Equal(1, result["invitations"]);
        Assert.Equal(1, result["jobs"]);
        Assert.Equal(0, result["metadata-orphans"]);
        Assert.Equal(0, result["media-version-tombstones"]);
        Assert.Contains(h.Host.Logs.RenderedWithProperties(), l => l.Contains("Housekeeping finished", StringComparison.Ordinal) && l.Contains("devices=1", StringComparison.Ordinal));

        await using var check = await h.ContextAsync();
        Assert.Equal(new[] { "open", "young" }, (await check.AdminNotices.Select(n => n.Code).ToListAsync(Ct)).Order(StringComparer.Ordinal));
        var bundleInstalls = await check.SecurityAudits.Where(a => a.Kind == SecurityAuditKind.AddonInstalled).Select(a => a.Id).ToListAsync(Ct);
        Assert.Equal(AddonFixtures.FirstPartyIds.Count, bundleInstalls.Count);
        Assert.Equal(new[] { ids["fresh"], ids["ipv4"], ids["ipv6"], ids["kept-180"] }.Concat(bundleInstalls).Order(), (await check.SecurityAudits.Select(a => a.Id).ToListAsync(Ct)).Order());
        var ipv4 = await check.SecurityAudits.SingleAsync(a => a.Id == ids["ipv4"], Ct);
        Assert.Equal("203.0.113.0/24", ipv4.Ip);
        Assert.Equal("{\"count\":2,\"reason\":\"credentials\"}", ipv4.Detail);
        Assert.Equal("198.51.100.0/24", (await check.SecurityAudits.SingleAsync(a => a.Id == ids["kept-180"], Ct)).Ip);
        Assert.Equal("2001:db8:abcd::/48", (await check.SecurityAudits.SingleAsync(a => a.Id == ids["ipv6"], Ct)).Ip);
        var fresh = await check.SecurityAudits.SingleAsync(a => a.Id == ids["fresh"], Ct);
        Assert.Equal(("203.0.113.78", true), (fresh.Ip, fresh.Detail.Contains("Eve", StringComparison.Ordinal)));
        Assert.Equal(new[] { recent.Id, stillLoggedIn.Id }.Order(), (await check.Devices.Select(d => d.Id).ToListAsync(Ct)).Order());
        Assert.Equal([stillLoggedIn.Id], await check.RefreshTokens.Select(t => t.DeviceId).ToListAsync(Ct));
        Assert.Equal([ids["reset"]], await check.PasswordResetCodes.Select(c => c.Id).ToListAsync(Ct));
        Assert.Equal([ids["invite"]], await check.Invitations.Select(i => i.Id).ToListAsync(Ct));
        var jobs = await check.Jobs.Where(j => j.Kind != JobKinds.Housekeeping).Select(j => j.Id).ToListAsync(Ct);
        Assert.Equal(new[] { ids["job"], ids["waiting"] }.Order(), jobs.Order());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Api_key_devices_stay_until_revoked_and_device_codes_go_30_days_after_expiry(DatabaseKind kind)
    {
        await using var h = await HousekeepingHost.StartAsync(kind, postgres);
        var now = h.Now;
        var user = NewUser("viewer");
        var idle = now - TimeSpan.FromDays(90) - Minute;
        var plain = new Device { UserId = user.Id, Name = "old tv", Platform = "web", CreatedAt = now - TimeSpan.FromDays(200), LastSeenAt = idle };
        var keyDevice = new Device { UserId = user.Id, Name = "IPTV", Platform = "api-key", CreatedAt = now - TimeSpan.FromDays(200), LastSeenAt = idle };
        var revokedKeyDevice = new Device
        {
            UserId = user.Id, Name = "old IPTV", Platform = "api-key", CreatedAt = now - TimeSpan.FromDays(200), LastSeenAt = idle,
            AccessRevokedAt = now - TimeSpan.FromDays(100),
        };
        var key = new ApiKey { UserId = user.Id, DeviceId = keyDevice.Id, Name = "IPTV", Hash = new string('a', 64), CreatedAt = now - TimeSpan.FromDays(200) };
        var deletedKey = new ApiKey
        {
            UserId = user.Id, DeviceId = revokedKeyDevice.Id, Name = "old IPTV", Hash = new string('b', 64), CreatedAt = now - TimeSpan.FromDays(200),
            DeletedAt = now - TimeSpan.FromDays(100),
        };
        var expired = NewDeviceCode('1', now - TimeSpan.FromDays(30) - TimeSpan.FromSeconds(1));
        var young = NewDeviceCode('2', now - TimeSpan.FromDays(30) + TimeSpan.FromSeconds(1));
        await h.SeedAsync(db =>
        {
            db.Users.Add(user);
            db.Devices.AddRange(plain, keyDevice, revokedKeyDevice);
            db.ApiKeys.AddRange(key, deletedKey);
            db.DeviceCodes.AddRange(expired, young);
        });

        var job = await h.RunAsync(JobKinds.Housekeeping);

        Assert.Equal(JobState.Succeeded, job.State);
        var result = HousekeepingHost.Result(job);
        Assert.Equal(2, result["devices"]);
        Assert.Equal(1, result["device-codes"]);
        await using var check = await h.ContextAsync();
        Assert.Equal([keyDevice.Id], await check.Devices.Select(d => d.Id).ToListAsync(Ct));
        Assert.Equal([key.Id], await check.ApiKeys.Select(k => k.Id).ToListAsync(Ct));
        Assert.Equal([young.Id], await check.DeviceCodes.Select(c => c.Id).ToListAsync(Ct));
    }

    private static DeviceCode NewDeviceCode(char hash, DateTimeOffset expiresAt) => new()
    {
        DeviceCodeHash = new string(hash, 64),
        UserCodeHash = new string(hash, 64),
        DeviceName = "Living room",
        Platform = "android-tv",
        RequestIp = "198.51.100.7",
        RequestPartition = "198.51.100.7",
        CreatedAt = expiresAt - TimeSpan.FromMinutes(10),
        ExpiresAt = expiresAt,
    };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Steps_run_in_batches_each_in_its_own_transaction(DatabaseKind kind)
    {
        var probe = new BatchProbe();
        await using var h = await HousekeepingHost.StartAsync(kind, postgres, s => s.AddSingleton<IHousekeepingStep>(probe));
        await h.SeedAsync(db =>
        {
            for (var i = 0; i < 5; i++)
                AddNotice(db, $"n{i}", h.Now - TimeSpan.FromDays(100));
        });

        var job = await h.RunAsync(JobKinds.Housekeeping);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal(5, HousekeepingHost.Result(job)["admin-notices"]);
        Assert.Equal(3, HousekeepingHost.Result(job)[BatchProbe.StepName]);
        Assert.Equal(3, probe.Transactions.Distinct().Count());
        Assert.Equal(3, probe.Committed);
        await using var check = await h.ContextAsync();
        Assert.False(await check.AdminNotices.AnyAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failing_step_stops_only_its_batches_and_the_job_fails_with_counters(DatabaseKind kind)
    {
        var failing = new FailingStep();
        await using var h = await HousekeepingHost.StartAsync(kind, postgres, s => s.AddSingleton<IHousekeepingStep>(failing));
        await h.SeedAsync(db =>
        {
            AddNotice(db, "old", h.Now - TimeSpan.FromDays(100));
            db.Jobs.Add(new Job { Kind = JobKinds.Scan, State = JobState.Succeeded, CreatedAt = h.Now - TimeSpan.FromDays(40), FinishedAt = h.Now - TimeSpan.FromDays(40) });
        });

        var job = await h.RunAsync(JobKinds.Housekeeping);

        Assert.Equal((JobState.Failed, HousekeepingJobHandler.StepFailedCode), (job.State, job.Error));
        var result = HousekeepingHost.Result(job);
        // Der erste Batch ist committet, der zweite verworfen, die Schritte davor und danach liefen.
        Assert.Equal(1, result[FailingStep.StepName]);
        Assert.Equal(1, result[FailingStep.StepName + HousekeepingJobHandler.FailedSuffix]);
        Assert.Equal(1, result["admin-notices"]);
        Assert.Equal(1, result["jobs"]);
        Assert.Equal(2, failing.Calls);
        await using var check = await h.ContextAsync();
        Assert.Equal(["first batch"], await check.AdminNotices.Select(n => n.Message).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Steps_under_scan_locks_skip_tonight_while_a_library_is_busy(DatabaseKind kind)
    {
        await using var h = await HousekeepingHost.StartAsync(kind, postgres);
        var library = new Library { Name = "Films", Type = VideoTypeNames.Movies, CreatedAt = h.Now };
        var item = new Item { LibraryId = library.Id, Kind = VideoKinds.Movie, Title = "A", SortTitle = "A", AddedAt = h.Now, UpdatedAt = h.Now };
        var tombstone = new MediaVersion { ItemId = item.Id, RemovedAt = h.Now - TimeSpan.FromDays(1) };
        tombstone.Files.Add(new MediaFile { Path = "/media/a.mkv", Size = 1, MTime = h.Now });
        var live = new MediaVersion { ItemId = item.Id };
        var orphan = new Genre { Name = "Western", NameKey = "western" };
        var used = new Genre { Name = "Drama", NameKey = "drama" };
        await h.SeedAsync(db =>
        {
            db.Libraries.Add(library);
            db.Add(item);
            db.MediaVersions.AddRange(tombstone, live);
            db.Genres.AddRange(orphan, used);
            db.ItemGenres.Add(new ItemGenre { ItemId = item.Id, GenreId = used.Id });
            db.Tags.Add(new Tag { Name = "old", NameKey = "old" });
            db.People.Add(new Person { Name = "Nobody", NameKey = "nobody" });
            db.Collections.Add(new Collection { Name = "Empty", NameKey = "empty" });
        });

        Job busy;
        await using (await h.Host.Services.GetRequiredService<IJobLock>().AcquireAsync(JobLockKeys.Scan(library.Id), Ct))
            busy = await h.RunAsync(JobKinds.Housekeeping);

        Assert.Equal(JobState.Succeeded, busy.State);
        var skipped = HousekeepingHost.Result(busy);
        Assert.Equal(1, skipped["metadata-orphans" + HousekeepingJobHandler.SkippedSuffix]);
        Assert.Equal(1, skipped["media-version-tombstones" + HousekeepingJobHandler.SkippedSuffix]);
        await using (var check = await h.ContextAsync())
        {
            Assert.Equal(2, await check.Genres.CountAsync(Ct));
            Assert.Equal(2, await check.MediaVersions.CountAsync(Ct));
        }

        var free = await h.RunAsync(JobKinds.Housekeeping);

        var result = HousekeepingHost.Result(free);
        Assert.Equal(4, result["metadata-orphans"]);
        Assert.Equal(1, result["media-version-tombstones"]);
        Assert.DoesNotContain("metadata-orphans" + HousekeepingJobHandler.SkippedSuffix, result.Keys);
        await using (var check = await h.ContextAsync())
        {
            Assert.Equal([used.Id], await check.Genres.Select(g => g.Id).ToListAsync(Ct));
            Assert.False(await check.Tags.AnyAsync(Ct) || await check.People.AnyAsync(Ct) || await check.Collections.AnyAsync(Ct));
            Assert.Equal([live.Id], await check.MediaVersions.Select(v => v.Id).ToListAsync(Ct));
            Assert.False(await check.MediaFiles.AnyAsync(Ct));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task People_seen_by_Discover_stay_30_days_without_credits(DatabaseKind kind)
    {
        await using var h = await HousekeepingHost.StartAsync(kind, postgres);
        var library = new Library { Name = "Films", Type = VideoTypeNames.Movies, CreatedAt = h.Now };
        var item = new Item { LibraryId = library.Id, Kind = VideoKinds.Movie, Title = "A", SortTitle = "A", AddedAt = h.Now, UpdatedAt = h.Now };
        var cutoff = h.Now - HousekeepingPeriods.DiscoverPeople;
        var stale = new Person { Name = "Stale", NameKey = "stale", ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = "1", CatalogueSeenAt = cutoff - Minute };
        var recent = new Person { Name = "Recent", NameKey = "recent", ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = "2", CatalogueSeenAt = cutoff + Minute };
        var credited = new Person { Name = "Credited", NameKey = "credited", ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = "3", CatalogueSeenAt = cutoff - TimeSpan.FromDays(100) };
        var never = new Person { Name = "Never", NameKey = "never", ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = "4" };
        await h.SeedAsync(db =>
        {
            db.Libraries.Add(library);
            db.Add(item);
            db.People.AddRange(stale, recent, credited, never);
            db.Credits.Add(new Credit { ItemId = item.Id, PersonId = credited.Id, Kind = CreditKind.Actor, Order = 0 });
        });

        var job = await h.RunAsync(JobKinds.Housekeeping);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal(2, HousekeepingHost.Result(job)["metadata-orphans"]);
        await using var check = await h.ContextAsync();
        Assert.Equal(["Credited", "Recent"], await check.People.OrderBy(p => p.Name).Select(p => p.Name).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_refresh_linking_a_genre_while_the_orphan_step_waits_keeps_the_link(DatabaseKind kind)
    {
        await using var h = await HousekeepingHost.StartAsync(kind, postgres, lockWait: TimeSpan.FromSeconds(20));
        var library = new Library { Name = "Films", Type = VideoTypeNames.Movies, CreatedAt = h.Now };
        var item = new Item { LibraryId = library.Id, Kind = VideoKinds.Movie, Title = "A", SortTitle = "A", AddedAt = h.Now, UpdatedAt = h.Now };
        var genre = new Genre { Name = "Western", NameKey = "western" };
        await h.SeedAsync(db =>
        {
            db.Libraries.Add(library);
            db.Add(item);
            db.Genres.Add(genre);
        });

        // Wie metadata-refresh: unter scan:{lib} eine vorhandene, bis eben verwaiste Stammzeile verknüpfen.
        Guid jobId;
        await using (await h.Host.Services.GetRequiredService<IJobLock>().AcquireAsync(JobLockKeys.Scan(library.Id), Ct))
        {
            jobId = (await h.EnqueueAsync(JobKinds.Housekeeping)).JobId;
            await h.WaitForAsync(jobId, JobState.Running);
            await Task.Delay(200, Ct);
            await h.SeedAsync(db => db.ItemGenres.Add(new ItemGenre { ItemId = item.Id, GenreId = genre.Id }));
        }
        var job = await h.WaitFinishedAsync(jobId);

        Assert.Equal(JobState.Succeeded, job.State);
        await using var check = await h.ContextAsync();
        Assert.True(await check.ItemGenres.AnyAsync(x => x.GenreId == genre.Id && x.ItemId == item.Id, Ct));
        Assert.True(await check.Genres.AnyAsync(g => g.Id == genre.Id, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_newest_library_delete_of_a_deleting_library_stays_so_a_restart_does_not_resume(DatabaseKind kind)
    {
        await using var h = await HousekeepingHost.StartAsync(kind, postgres);
        var library = new Library { Name = "Old films", Type = VideoTypeNames.Movies, CreatedAt = h.Now - TimeSpan.FromDays(60), DeletingAt = h.Now - TimeSpan.FromDays(45) };
        var older = LibraryDelete(library.Id, h.Now - TimeSpan.FromDays(45));
        var newest = LibraryDelete(library.Id, h.Now - TimeSpan.FromDays(31));
        await h.SeedAsync(db =>
        {
            db.Libraries.Add(library);
            db.Jobs.AddRange(older, newest);
        });

        var job = await h.RunAsync(JobKinds.Housekeeping);
        Assert.Equal(1, HousekeepingHost.Result(job)["jobs"]);
        await h.RestartAsync();
        await Task.Delay(500, Ct);

        await using var check = await h.ContextAsync();
        var deletes = await check.Jobs.Where(j => j.Kind == JobKinds.LibraryDelete).ToListAsync(Ct);
        Assert.Equal((newest.Id, JobState.Failed), (Assert.Single(deletes).Id, deletes[0].State));
        Assert.False(await check.AdminNotices.AnyAsync(n => n.Code == LibraryDeleteRecovery.ResumedCode, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Db_maintenance_runs_without_error_and_does_not_block_writers(DatabaseKind kind)
    {
        await using var h = await HousekeepingHost.StartAsync(kind, postgres);
        await h.SeedAsync(db =>
        {
            for (var i = 0; i < 50; i++)
                AddNotice(db, $"n{i}", null);
        });

        // Ein Leser mit offener Transaktion: SQLite darf das WAL dann nicht kürzen, aber weder warten noch scheitern.
        // Microsoft.Data.Sqlite beginnt sonst mit BEGIN IMMEDIATE (Schreibsperre), ein Leser braucht BEGIN DEFERRED.
        await using var reader = h.Db.CreateProvider() is SqliteProvider sqlite
            ? new SqliteConnection(sqlite.ConnectionString)
            : (System.Data.Common.DbConnection)new NpgsqlConnection(h.Db.ConnectionString);
        await reader.OpenAsync(Ct);
        await using var transaction = reader is SqliteConnection lite ? lite.BeginTransaction(deferred: true) : await reader.BeginTransactionAsync(Ct);
        await using (var count = reader.CreateCommand())
        {
            count.Transaction = transaction;
            count.CommandText = "SELECT count(*) FROM \"AdminNotice\"";
            Assert.Equal(50L, Convert.ToInt64(await count.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture));
        }

        var started = DateTime.UtcNow;
        var jobId = (await h.EnqueueAsync(JobKinds.DbMaintenance)).JobId;
        await h.SeedAsync(db => AddNotice(db, "written meanwhile", null));
        var job = await h.WaitFinishedAsync(jobId);

        Assert.True(job.State == JobState.Succeeded, job.Error);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
        if (kind == DatabaseKind.Sqlite)
            Assert.Contains("wal-checkpointed", HousekeepingHost.Result(job).Keys);
        await transaction.RollbackAsync(Ct);

        var again = await h.RunAsync(JobKinds.DbMaintenance);
        Assert.Equal(JobState.Succeeded, again.State);
        if (kind == DatabaseKind.Sqlite)
            Assert.Equal(1, HousekeepingHost.Result(again)["wal-truncated"]);
    }

    [Theory]
    [InlineData("192.0.2.123", "192.0.2.0/24")]
    [InlineData("::ffff:192.0.2.200", "192.0.2.0/24")]
    [InlineData("2001:db8:ffff:1:2:3:4:5", "2001:db8:ffff::/48")]
    [InlineData("not an ip", null)]
    public void Ips_are_truncated_to_their_network(string ip, string? expected) =>
        Assert.Equal(expected, SecurityAuditIpTruncationStep.Truncate(ip));

    private static void AddNotice(SnugshelfDbContext db, string code, DateTimeOffset? acknowledgedAt) => db.AdminNotices.Add(new AdminNotice
    {
        Code = code,
        Message = code,
        CreatedAt = DateTimeOffset.UtcNow - TimeSpan.FromDays(200),
        LastSeenAt = DateTimeOffset.UtcNow - TimeSpan.FromDays(200),
        AcknowledgedAt = acknowledgedAt,
    });

    private static SecurityAudit Audit(Dictionary<string, Guid> ids, string key, SecurityAuditKind kind, string ip, string detail, DateTimeOffset at) =>
        Keep(ids, key, new SecurityAudit { Kind = kind, Ip = ip, Detail = detail, At = at });

    private static T Keep<T>(Dictionary<string, Guid> ids, string key, T entity) where T : Entity
    {
        ids[key] = entity.Id;
        return entity;
    }

    private static RefreshToken Token(Guid deviceId, DateTimeOffset expiresAt, DateTimeOffset? revoked = null) => new()
    {
        DeviceId = deviceId,
        FamilyId = Guid.CreateVersion7(),
        Hash = Guid.NewGuid().ToString("N"),
        CreatedAt = expiresAt - TimeSpan.FromDays(90),
        ExpiresAt = expiresAt,
        RevokedAt = revoked,
    };

    private static Job LibraryDelete(Guid libraryId, DateTimeOffset at) => new()
    {
        Kind = JobKinds.LibraryDelete,
        State = JobState.Failed,
        TargetType = JobTargetTypes.Library,
        TargetId = libraryId,
        Error = "library.delete_failed",
        CreatedAt = at,
        StartedAt = at,
        FinishedAt = at,
    };

    /// <summary>Drei Aufrufe, je einer mit <c>More</c> bis auf den letzten, merkt sich Transaktion und Commit.</summary>
    private sealed class BatchProbe : IHousekeepingStep
    {
        public const string StepName = "batch-probe";

        private int _calls;

        public string Name => StepName;

        public int Order => 5;

        public List<Guid> Transactions { get; } = [];

        private int _committed;

        public int Committed => Volatile.Read(ref _committed);

        public Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
        {
            Transactions.Add(db.Database.CurrentTransaction!.TransactionId);
            _calls++;
            return Task.FromResult(new HousekeepingStepResult(1, More: _calls < 3, new AfterCommit(() => Interlocked.Increment(ref _committed))));
        }
    }

    /// <summary>Erster Aufruf ändert eine Zeile und will mehr, der zweite ändert wieder und wirft (wird verworfen).</summary>
    private sealed class FailingStep : IHousekeepingStep
    {
        public const string StepName = "failing";

        public string Name => StepName;

        public int Order => 15;

        public int Calls { get; private set; }

        public async Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
        {
            Calls++;
            db.AdminNotices.Add(new AdminNotice { Code = $"probe-{Calls}", Message = Calls == 1 ? "first batch" : "second batch", CreatedAt = context.Now, LastSeenAt = context.Now });
            await Task.Yield();
            return Calls == 1 ? new HousekeepingStepResult(1, More: true) : throw new InvalidOperationException("broken step");
        }
    }
}
