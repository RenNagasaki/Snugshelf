using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Tests.Addons.Packages;
using static Snugshelf.IntegrationTests.Addons.Api.AddonApiHost;

namespace Snugshelf.IntegrationTests.Addons.Api;

/// <summary>
/// <c>POST install/inspect</c>, <c>POST install</c>, <c>POST {id}/update</c> and <c>POST update-check</c> (work package
/// scope items 5, 11 and 15, plan task T8a): answers, refusals, the password rule and the audit. Both providers.
/// </summary>
public sealed class AddonInstallApiTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_signed_url_package_is_inspected_without_installing_then_committed_with_the_password_and_audited(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        var key = TestPackages.Key(81);
        await h.TrustAsync(key, "Example key");
        var fingerprint = TestPackages.TrustedKey(key).Fingerprint;
        var package = Package(h.Source(), new TestPackageOptions { SigningKey = key });

        using var inspected = await h.PostAsync("/install/inspect", h.ServeUrl(package));

        Assert.Equal(HttpStatusCode.OK, inspected.StatusCode);
        var inspection = await JsonAsync(inspected);
        Assert.Equal((AddonId, "1.0.0", "Example", "MIT", "https://example.org/pkg", "signed", fingerprint, "Example key"),
            (inspection.GetProperty("addonId").GetString(), inspection.GetProperty("version").GetString(), inspection.GetProperty("publisher").GetString(),
                inspection.GetProperty("license").GetString(), inspection.GetProperty("source").GetString(), inspection.GetProperty("trust").GetString(),
                inspection.GetProperty("keyFingerprint").GetString(), inspection.GetProperty("keyName").GetString()));
        Assert.Equal(("url", PackageUrl, "new", "Paket"),
            (inspection.GetProperty("packageSource").GetString(), inspection.GetProperty("sourceLabel").GetString(), inspection.GetProperty("kind").GetString(),
                inspection.GetProperty("names").GetProperty("de").GetString()));
        Assert.Equal("casts", Assert.Single(inspection.GetProperty("contributes").GetProperty("libraryTypes").EnumerateArray()).GetString());
        Assert.Null(await h.StateAsync());
        Assert.Equal([".staging", .. AddonFixtures.FirstPartyIds], Directory.EnumerateFileSystemEntries(h.AddonsRoot).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        using var committed = await h.PostAsync("/install", new { token = inspection.GetProperty("token").GetString(), password = Password });

        Assert.Equal(HttpStatusCode.OK, committed.StatusCode);
        var body = await JsonAsync(committed);
        Assert.Equal((AddonId, "1.0.0", "new", "signed", false),
            (body.GetProperty("addonId").GetString(), body.GetProperty("version").GetString(), body.GetProperty("kind").GetString(),
                body.GetProperty("trust").GetString(), body.GetProperty("awaitingConfirmation").GetBoolean()));
        Assert.True(File.Exists(Path.Combine(h.VersionFolder(AddonId, "1.0.0"), "addon.json")));
        var (addon, restartPending) = await h.ListedAsync();
        Assert.Equal(("installed", "signed", fingerprint, true, true),
            (addon.GetProperty("status").GetString(), addon.GetProperty("trust").GetString(), addon.GetProperty("keyFingerprint").GetString(),
                addon.GetProperty("restartPending").GetBoolean(), restartPending));
        var audits = await h.AuditsAsync(SecurityAuditKind.AddonInstalled);
        Assert.Equal([AddonId, .. AddonFixtures.FirstPartyIds], audits.Select(a => (string?)JsonNode.Parse(a.Detail)!["addonId"]).Order(StringComparer.Ordinal));
        var audit = audits.Single(a => a.ActorId is not null);
        var detail = JsonNode.Parse(audit.Detail)!;
        Assert.Equal((h.Root.Id, "url", PackageUrl, "signed"),
            (audit.ActorId, (string?)detail["source"], (string?)detail["sourceLabel"], (string?)detail["trust"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Inspect_refuses_a_bad_body_a_blocked_or_unreachable_url_a_wrong_hash_a_damaged_file_and_an_older_version(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        var package = Package(h.Source());
        var sha = Sha256(package);
        h.Web.Serve(PackageUrl, package);
        var invalid = (HttpStatusCode.BadRequest, ProblemCodes.BadRequest);

        Assert.Equal(invalid, await ProblemAsync(await h.PostAsync("/install/inspect", new { })));
        Assert.Equal(invalid, await ProblemAsync(await h.PostAsync("/install/inspect", new { url = PackageUrl })));
        Assert.Equal(invalid, await ProblemAsync(await h.PostAsync("/install/inspect",
            new { url = PackageUrl, sha256 = sha, repositoryId = Guid.CreateVersion7(), addonId = AddonId, version = "1.0.0" })));
        Assert.Equal(invalid, await ProblemAsync(await h.PostAsync("/install/inspect", new { repositoryId = Guid.CreateVersion7(), addonId = AddonId })));
        using (var shortHash = await h.PostAsync("/install/inspect", new { url = PackageUrl, sha256 = sha[..63] }))
        {
            Assert.Equal(invalid, await ProblemAsync(shortHash));
            Assert.Equal("The SHA-256 checksum must be 64 hexadecimal characters. Check the checksum.",
                (await JsonAsync(shortHash)).GetProperty("detail").GetString());
        }
        Assert.Equal(invalid, await ProblemAsync(await h.PostAsync("/install/inspect", new { url = PackageUrl, sha256 = "g" + sha[1..] })));

        Assert.Equal((HttpStatusCode.BadRequest, "addon.url_not_allowed"),
            await ProblemAsync(await h.PostAsync("/install/inspect", new { url = "http://dl.example.org/pkg.snugaddon", sha256 = sha })));
        Assert.Equal((HttpStatusCode.BadRequest, "addon.url_not_allowed"),
            await ProblemAsync(await h.PostAsync("/install/inspect", new { url = "https://127.0.0.1/pkg.snugaddon", sha256 = sha })));
        Assert.Equal((HttpStatusCode.BadGateway, "addon.download_failed"),
            await ProblemAsync(await h.PostAsync("/install/inspect", new { url = "https://dl.example.org/missing.snugaddon", sha256 = sha })));
        Assert.Equal((HttpStatusCode.BadRequest, "addon.hash_mismatch"),
            await ProblemAsync(await h.PostAsync("/install/inspect", new { url = PackageUrl, sha256 = new string('0', 64) })));
        var damaged = "not a zip"u8.ToArray();
        using (var notZip = await h.PostAsync("/install/inspect", h.ServeUrl(damaged, "https://dl.example.org/damaged.snugaddon")))
        {
            Assert.Equal((HttpStatusCode.BadRequest, "addon.package_invalid"), await ProblemAsync(notZip));
            Assert.Equal("The file is not a readable addon package (not a valid zip archive). Ask the publisher for a valid package.",
                (await JsonAsync(notZip)).GetProperty("detail").GetString());
        }

        await h.InstallAsync(package);
        using var older = await h.PostAsync("/install/inspect", h.ServeUrl(Package(h.Source("0.9.0")), "https://dl.example.org/old.snugaddon"));
        Assert.Equal((HttpStatusCode.Conflict, "addon.version_not_newer"), await ProblemAsync(older));
        Assert.Equal(["1.0.0"], Directory.EnumerateDirectories(Path.Combine(h.AddonsRoot, AddonId)).Select(Path.GetFileName));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Inspect_answers_413_for_a_package_above_the_limit(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres, settings: ("Addons:MaxPackageMiB", "1"));
        var noise = new byte[1536 * 1024];
        new Random(7).NextBytes(noise);
        var package = Package(h.Source(), new TestPackageOptions { ExtraEntries = [new TestPackageEntry("lib/noise.bin", noise)] });

        using var response = await h.PostAsync("/install/inspect", h.ServeUrl(package));

        Assert.Equal((HttpStatusCode.RequestEntityTooLarge, "addon.package_too_large"), await ProblemAsync(response));
        Assert.Null(await h.StateAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Inspect_of_a_repository_entry_downloads_its_package_and_refuses_an_unknown_repository_entry_and_hash(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        var repositoryId = await h.AddRepositoryAsync();
        var package = Package(h.Source("2.0.0"));
        h.ServeIndex(package, "2.0.0");

        using var inspected = await h.PostAsync("/install/inspect", new { repositoryId, addonId = AddonId, version = "2.0.0" });

        Assert.Equal(HttpStatusCode.OK, inspected.StatusCode);
        var inspection = await JsonAsync(inspected);
        Assert.Equal(("2.0.0", "repository", "Example addons", "unsigned"),
            (inspection.GetProperty("version").GetString(), inspection.GetProperty("packageSource").GetString(),
                inspection.GetProperty("sourceLabel").GetString(), inspection.GetProperty("trust").GetString()));

        Assert.Equal((HttpStatusCode.NotFound, "addon.repository_not_found"),
            await ProblemAsync(await h.PostAsync("/install/inspect", new { repositoryId = Guid.CreateVersion7(), addonId = AddonId, version = "2.0.0" })));
        Assert.Equal((HttpStatusCode.NotFound, "addon.not_found"),
            await ProblemAsync(await h.PostAsync("/install/inspect", new { repositoryId, addonId = AddonId, version = "3.0.0" })));
        h.ServeIndex(package, "2.0.0", sha256: new string('b', 64));
        Assert.Equal((HttpStatusCode.BadRequest, "addon.hash_mismatch"),
            await ProblemAsync(await h.PostAsync("/install/inspect", new { repositoryId, addonId = AddonId, version = "2.0.0" })));
        Assert.Null(await h.StateAsync());
    }

    private const string EntryMismatchText =
        "The package does not match the repository entry (different addon id or version). Ask the repository owner to fix the entry.";

    private static async Task AssertEntryMismatchAsync(AddonApiHost h, HttpResponseMessage response)
    {
        Assert.Equal((HttpStatusCode.BadRequest, "addon.package_invalid"), await ProblemAsync(response));
        Assert.Equal(EntryMismatchText, (await JsonAsync(response)).GetProperty("detail").GetString());
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(h.AddonsRoot, ".staging")));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Inspect_of_a_repository_entry_refuses_a_package_with_another_id_or_version_and_keeps_no_staging(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        var repositoryId = await h.AddRepositoryAsync();

        h.ServeIndex(Package(h.Source("2.0.0", addonId: "org.example.other")), "2.0.0");
        using (var otherId = await h.PostAsync("/install/inspect", new { repositoryId, addonId = AddonId, version = "2.0.0" }))
            await AssertEntryMismatchAsync(h, otherId);

        h.ServeIndex(Package(h.Source("2.0.1")), "2.0.0");
        using (var otherVersion = await h.PostAsync("/install/inspect", new { repositoryId, addonId = AddonId, version = "2.0.0" }))
            await AssertEntryMismatchAsync(h, otherVersion);

        Assert.Null(await h.StateAsync());
        Assert.Null(await h.StateAsync("org.example.other"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Update_refuses_a_package_with_another_id_or_version_than_the_found_entry(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        var repositoryId = await h.AddRepositoryAsync();
        await h.InstallAsync(Package(h.Source("1.0.0")));
        await h.ChangeStateAsync(r =>
        {
            r.UpdateVersion = "1.1.0";
            r.UpdateRepositoryId = repositoryId;
        });

        h.ServeIndex(Package(h.Source("1.1.0", addonId: "org.example.other")), "1.1.0");
        using (var otherId = await h.PostAsync($"/{AddonId}/update", new { }))
            await AssertEntryMismatchAsync(h, otherId);

        h.ServeIndex(Package(h.Source("1.2.0")), "1.1.0");
        using (var otherVersion = await h.PostAsync($"/{AddonId}/update", new { }))
            await AssertEntryMismatchAsync(h, otherVersion);

        var row = await h.StateAsync();
        Assert.Equal(("1.0.0", (string?)null), (row!.InstalledVersion, row.PendingVersion));
        Assert.Null(await h.StateAsync("org.example.other"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Install_refuses_without_token_or_password_a_wrong_password_an_unknown_token_and_unsigned_without_confirmation(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        var token = await h.InspectAsync(Package(h.Source()));
        var invalid = (HttpStatusCode.BadRequest, ProblemCodes.BadRequest);

        Assert.Equal(invalid, await ProblemAsync(await h.PostAsync("/install", new { password = Password })));
        using (var missing = await h.PostAsync("/install", new { token, confirmUnsigned = true }))
        {
            Assert.Equal(invalid, await ProblemAsync(missing));
            Assert.Equal("Your password is missing for this addon action. Enter it and try again.", (await JsonAsync(missing)).GetProperty("detail").GetString());
        }
        Assert.Equal((HttpStatusCode.Forbidden, ProblemCodes.InvalidCredentials),
            await ProblemAsync(await h.PostAsync("/install", new { token, confirmUnsigned = true, password = "wrong horse" })));
        Assert.Equal((HttpStatusCode.NotFound, "addon.inspection_not_found"),
            await ProblemAsync(await h.PostAsync("/install", new { token = new string('a', 32), confirmUnsigned = true, password = Password })));
        Assert.Equal((HttpStatusCode.BadRequest, "addon.unsigned_needs_confirmation"),
            await ProblemAsync(await h.PostAsync("/install", new { token, password = Password })));
        Assert.Null(await h.StateAsync());
        Assert.Equal(AddonFixtures.FirstPartyIds, (await h.AuditsAsync(SecurityAuditKind.AddonInstalled)).Select(a => (string?)JsonNode.Parse(a.Detail)!["addonId"]));

        using var committed = await h.PostAsync("/install", new { token, confirmUnsigned = true, password = Password });
        Assert.Equal(HttpStatusCode.OK, committed.StatusCode);
        var row = await h.StateAsync();
        Assert.Equal((AddonStatus.Installed, true, h.Root.Id), (row!.Status, row.UnsignedConfirmed, row.InstalledByUserId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Install_answers_429_after_too_many_wrong_passwords(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        var token = await h.InspectAsync(Package(h.Source()));
        for (var i = 0; i <= FailedAttemptThrottle.FreeAttempts; i++)
            Assert.Equal((HttpStatusCode.Forbidden, ProblemCodes.InvalidCredentials),
                await ProblemAsync(await h.PostAsync("/install", new { token, confirmUnsigned = true, password = "wrong horse" })));

        using var throttled = await h.PostAsync("/install", new { token, confirmUnsigned = true, password = Password });

        Assert.Equal((HttpStatusCode.TooManyRequests, ProblemCodes.TooManyAttempts), await ProblemAsync(throttled));
        Assert.Null(await h.StateAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Install_answers_409_while_the_addon_lock_or_the_backup_lock_is_held_and_404_after_the_inspection_expired(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        var token = await h.InspectAsync(Package(h.Source()));
        var body = new { token, confirmUnsigned = true, password = Password };

        await using (await h.Locks.TryAcquireAsync(JobLockKeys.AddonInstall(AddonId), Ct))
            Assert.Equal((HttpStatusCode.Conflict, "addon.busy"), await ProblemAsync(await h.PostAsync("/install", body)));
        await using (await h.Locks.TryAcquireAsync(JobLockKeys.Backup, Ct))
            Assert.Equal((HttpStatusCode.Conflict, "server.busy"), await ProblemAsync(await h.PostAsync("/install", body)));
        Assert.Null(await h.StateAsync());

        h.Host.Clock.Advance(TimeSpan.FromMinutes(31));
        var fresh = (await h.Host.LoginAsync("root", Password, Ct)).AccessToken;
        Assert.Equal((HttpStatusCode.NotFound, "addon.inspection_not_found"), await ProblemAsync(await h.PostAsync("/install", body, fresh)));
        Assert.Null(await h.StateAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Update_inspects_the_found_version_and_refuses_an_unknown_addon_and_an_addon_without_update(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        var repositoryId = await h.AddRepositoryAsync();
        await h.InstallAsync(Package(h.Source("1.0.0")));
        Assert.Equal((HttpStatusCode.Conflict, "addon.no_update"), await ProblemAsync(await h.PostAsync($"/{AddonId}/update", new { })));
        Assert.Equal((HttpStatusCode.NotFound, "addon.not_found"), await ProblemAsync(await h.PostAsync("/org.example.unknown/update", new { })));

        h.ServeIndex(Package(h.Source("1.1.0")), "1.1.0");
        await h.ChangeStateAsync(r =>
        {
            r.UpdateVersion = "1.1.0";
            r.UpdateRepositoryId = repositoryId;
        });
        var (listed, _) = await h.ListedAsync();
        Assert.Equal(("1.1.0", repositoryId),
            (listed.GetProperty("update").GetProperty("version").GetString(), listed.GetProperty("update").GetProperty("repositoryId").GetGuid()));

        using var inspected = await h.PostAsync($"/{AddonId}/update", new { });

        Assert.Equal(HttpStatusCode.OK, inspected.StatusCode);
        var inspection = await JsonAsync(inspected);
        Assert.Equal(("1.1.0", "1.0.0", "pending", "repository"),
            (inspection.GetProperty("version").GetString(), inspection.GetProperty("installedVersion").GetString(),
                inspection.GetProperty("kind").GetString(), inspection.GetProperty("packageSource").GetString()));
        using var committed = await h.PostAsync("/install",
            new { token = inspection.GetProperty("token").GetString(), confirmUnsigned = true, password = Password });
        Assert.Equal(HttpStatusCode.OK, committed.StatusCode);
        Assert.Equal(("1.0.0", "1.1.0"), ((await h.StateAsync())!.InstalledVersion, (await h.StateAsync())!.PendingVersion));
        var audit = Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonUpdated));
        Assert.Equal(("1.1.0", "1.0.0", "repository"),
            ((string?)JsonNode.Parse(audit.Detail)!["version"], (string?)JsonNode.Parse(audit.Detail)!["previousVersion"],
                (string?)JsonNode.Parse(audit.Detail)!["source"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Update_check_answers_202_and_returns_the_queued_job_instead_of_a_second(DatabaseKind kind)
    {
        var gate = new GateJobHandler(JobKinds.AddonUpdateCheck);
        await using var h = await StartAsync(kind, postgres, s => ReplaceHandler(s, gate));

        using var first = await h.PostAsync("/update-check", new { });
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var running = (await JsonAsync(first)).GetProperty("jobId").GetGuid();
        await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        using var second = await h.PostAsync("/update-check", new { });
        using var third = await h.PostAsync("/update-check", new { });
        gate.Release.SetResult();

        Assert.Equal((HttpStatusCode.Accepted, HttpStatusCode.Accepted), (second.StatusCode, third.StatusCode));
        var queued = (await JsonAsync(second)).GetProperty("jobId").GetGuid();
        Assert.NotEqual(running, queued);
        Assert.Equal(queued, (await JsonAsync(third)).GetProperty("jobId").GetGuid());
        Assert.Equal($"jobs/{running}", first.Headers.Location?.OriginalString);
        Assert.Equal(JobKinds.AddonUpdateCheck, (await h.JobAsync(queued)).Kind);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_addon_admin_route_answers_403_for_a_user(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        await h.AddStateAsync(status: AddonStatus.Missing);
        var token = h.UserToken;

        var statuses = new[]
        {
            (await h.GetAsync("", token)).StatusCode,
            (await h.PutAsync($"/{AddonId}/enabled", new { enabled = false }, token)).StatusCode,
            (await h.PostAsync("/install/inspect", new { url = PackageUrl, sha256 = new string('a', 64) }, token)).StatusCode,
            (await h.PostAsync("/install", new { token = new string('a', 32), password = Password }, token)).StatusCode,
            (await h.PostAsync($"/{AddonId}/update", new { }, token)).StatusCode,
            (await h.PostAsync($"/{AddonId}/confirm", new { password = Password }, token)).StatusCode,
            (await h.DeleteAsync($"/{AddonId}", token)).StatusCode,
            (await h.DeleteAsync($"/{AddonId}/removal", token)).StatusCode,
            (await h.PostAsync($"/{AddonId}/delete-data", new { password = Password }, token)).StatusCode,
            (await h.PostAsync("/update-check", new { }, token)).StatusCode,
        };

        Assert.All(statuses, s => Assert.Equal(HttpStatusCode.Forbidden, s));
        Assert.Equal((AddonStatus.Missing, true, false), ((await h.StateAsync())!.Status, (await h.StateAsync())!.Enabled, (await h.StateAsync())!.RemovePending));
    }
}
