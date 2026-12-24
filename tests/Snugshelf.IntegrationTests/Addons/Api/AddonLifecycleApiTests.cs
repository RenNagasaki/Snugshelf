using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Http;
using static Snugshelf.IntegrationTests.Addons.Api.AddonApiHost;

namespace Snugshelf.IntegrationTests.Addons.Api;

/// <summary>
/// <c>POST {id}/confirm</c>, <c>DELETE {id}</c>, <c>DELETE {id}/removal</c>, <c>PUT {id}/enabled</c> and
/// <c>POST {id}/delete-data</c> (work package scope items 7, 12, 13 and 15, plan task T8a). Both providers.
/// </summary>
public sealed class AddonLifecycleApiTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Confirm_with_the_password_makes_an_awaiting_addon_installed_and_audits_it(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        await h.AddStateAsync(status: AddonStatus.AwaitingConfirmation, change: r =>
        {
            r.UnsignedConfirmed = false;
            r.TrustedPublisherKey = new string('c', 64);
        });

        using var response = await h.PostAsync($"/{AddonId}/confirm", new { password = Password });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal((AddonId, "1.0.0", new string('c', 64)),
            (body.GetProperty("addonId").GetString(), body.GetProperty("installedVersion").GetString(), body.GetProperty("lostFingerprint").GetString()));
        var row = await h.StateAsync();
        Assert.Equal((AddonStatus.Installed, true, (string?)null), (row!.Status, row.UnsignedConfirmed, row.TrustedPublisherKey));
        var audit = Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonUnsignedConfirmed));
        Assert.Equal((h.Root.Id, new string('c', 64)), (audit.ActorId, (string?)JsonNode.Parse(audit.Detail)!["fingerprint"]));
        var (listed, restartPending) = await h.ListedAsync();
        Assert.Equal(("installed", "unsigned", true), (listed.GetProperty("status").GetString(), listed.GetProperty("trust").GetString(), restartPending));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Confirm_refuses_without_or_with_a_wrong_password_an_unknown_addon_one_that_waits_for_nothing_and_a_held_lock(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        await h.AddStateAsync(status: AddonStatus.AwaitingConfirmation, change: r => r.UnsignedConfirmed = false);
        await h.AddStateAsync("org.example.loaded");

        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.BadRequest), await ProblemAsync(await h.PostAsync($"/{AddonId}/confirm", new { })));
        Assert.Equal((HttpStatusCode.Forbidden, ProblemCodes.InvalidCredentials),
            await ProblemAsync(await h.PostAsync($"/{AddonId}/confirm", new { password = "wrong horse" })));
        using (var unknown = await h.PostAsync("/org.example.unknown/confirm", new { password = Password }))
        {
            Assert.Equal((HttpStatusCode.NotFound, "addon.not_found"), await ProblemAsync(unknown));
            Assert.Equal("org.example.unknown", (await JsonAsync(unknown)).GetProperty("addonId").GetString());
        }
        Assert.Equal((HttpStatusCode.Conflict, "addon.not_awaiting_confirmation"),
            await ProblemAsync(await h.PostAsync("/org.example.loaded/confirm", new { password = Password })));
        await using (await h.Locks.TryAcquireAsync(JobLockKeys.AddonInstall(AddonId), Ct))
            Assert.Equal((HttpStatusCode.Conflict, "addon.busy"), await ProblemAsync(await h.PostAsync($"/{AddonId}/confirm", new { password = Password })));

        Assert.Equal(AddonStatus.AwaitingConfirmation, (await h.StateAsync())!.Status);
        Assert.Empty(await h.AuditsAsync(SecurityAuditKind.AddonUnsignedConfirmed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Remove_marks_the_addon_drops_its_pending_version_audits_and_undo_takes_the_mark_back(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        await h.AddStateAsync(change: r =>
        {
            r.PendingVersion = "1.1.0";
            r.PendingContentDigest = new string('d', 64);
            r.PendingUnsignedConfirmed = true;
        });

        using var removed = await h.DeleteAsync($"/{AddonId}");

        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        var view = await JsonAsync(removed);
        Assert.Equal((true, true, JsonValueKind.Null, JsonValueKind.Null),
            (view.GetProperty("removePending").GetBoolean(), view.GetProperty("restartPending").GetBoolean(),
                view.GetProperty("pendingVersion").ValueKind, view.GetProperty("pendingTrust").ValueKind));
        var row = await h.StateAsync();
        Assert.Equal((true, (string?)null, (string?)null, false), (row!.RemovePending, row.PendingVersion, row.PendingContentDigest, row.PendingUnsignedConfirmed));
        var audit = Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonRemoved));
        var detail = JsonNode.Parse(audit.Detail)!;
        Assert.Equal((h.Root.Id, AddonId, "1.0.0", "1.1.0"),
            (audit.ActorId, (string?)detail["addonId"], (string?)detail["version"], (string?)detail["pendingVersion"]));

        using var undone = await h.DeleteAsync($"/{AddonId}/removal");

        Assert.Equal(HttpStatusCode.OK, undone.StatusCode);
        Assert.False((await JsonAsync(undone)).GetProperty("removePending").GetBoolean());
        row = await h.StateAsync();
        Assert.Equal((false, (string?)null), (row!.RemovePending, row.PendingVersion));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Remove_and_undo_refuse_an_unknown_addon_a_repeated_call_and_a_held_lock(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        await h.AddStateAsync();

        Assert.Equal((HttpStatusCode.NotFound, "addon.not_found"), await ProblemAsync(await h.DeleteAsync("/org.example.unknown")));
        Assert.Equal((HttpStatusCode.NotFound, "addon.not_found"), await ProblemAsync(await h.DeleteAsync("/org.example.unknown/removal")));
        Assert.Equal((HttpStatusCode.Conflict, "addon.not_remove_pending"), await ProblemAsync(await h.DeleteAsync($"/{AddonId}/removal")));
        await using (await h.Locks.TryAcquireAsync(JobLockKeys.AddonInstall(AddonId), Ct))
            Assert.Equal((HttpStatusCode.Conflict, "addon.busy"), await ProblemAsync(await h.DeleteAsync($"/{AddonId}")));
        Assert.False((await h.StateAsync())!.RemovePending);

        Assert.Equal(HttpStatusCode.OK, (await h.DeleteAsync($"/{AddonId}")).StatusCode);
        Assert.Equal((HttpStatusCode.Conflict, "addon.remove_pending"), await ProblemAsync(await h.DeleteAsync($"/{AddonId}")));
        await using (await h.Locks.TryAcquireAsync(JobLockKeys.AddonInstall(AddonId), Ct))
            Assert.Equal((HttpStatusCode.Conflict, "addon.busy"), await ProblemAsync(await h.DeleteAsync($"/{AddonId}/removal")));
        Assert.True((await h.StateAsync())!.RemovePending);
        Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonRemoved));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Enabling_takes_the_addon_lock(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        await h.AddStateAsync();

        await using (await h.Locks.TryAcquireAsync(JobLockKeys.AddonInstall(AddonId), Ct))
            Assert.Equal((HttpStatusCode.Conflict, "addon.busy"), await ProblemAsync(await h.PutAsync($"/{AddonId}/enabled", new { enabled = false })));
        Assert.True((await h.StateAsync())!.Enabled);
        Assert.Empty(await h.AuditsAsync(SecurityAuditKind.AddonDisabled));

        using var response = await h.PutAsync($"/{AddonId}/enabled", new { enabled = false });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False((await JsonAsync(response)).GetProperty("enabled").GetBoolean());
        Assert.False((await h.StateAsync())!.Enabled);
        Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonDisabled));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Delete_data_with_the_password_queues_one_job_for_the_removed_addon(DatabaseKind kind)
    {
        var gate = new GateJobHandler(JobKinds.AddonDeleteData);
        await using var h = await StartAsync(kind, postgres, s => ReplaceHandler(s, gate));
        var state = await h.AddStateAsync(status: AddonStatus.Missing);

        using var first = await h.PostAsync($"/{AddonId}/delete-data", new { password = Password });

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var jobId = (await JsonAsync(first)).GetProperty("jobId").GetGuid();
        Assert.Equal($"jobs/{jobId}", first.Headers.Location?.OriginalString);
        var job = await h.JobAsync(jobId);
        Assert.Equal((JobKinds.AddonDeleteData, JobTargetTypes.Addon, (Guid?)state.Id, h.Root.Id.ToString("D")),
            (job.Kind, job.TargetType, job.TargetId, (string?)JsonNode.Parse(job.Parameters)!["userId"]));
        await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        using var second = await h.PostAsync($"/{AddonId}/delete-data", new { password = Password });
        gate.Release.SetResult();

        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.Equal(jobId, (await JsonAsync(second)).GetProperty("jobId").GetGuid());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Delete_data_refuses_without_or_with_a_wrong_password_an_unknown_or_installed_addon_data_in_use_and_a_held_lock(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        await h.AddStateAsync(status: AddonStatus.Missing, change: r => r.Contributes = """{"libraryTypes":["casts"]}""");
        await h.AddStateAsync("org.example.loaded");
        await h.AddStateAsync("org.example.free", AddonStatus.Missing, r => r.Contributes = """{"libraryTypes":["zines"]}""");
        await using (var db = await h.Host.DbAsync(Ct))
        {
            db.Libraries.Add(new Library { Name = "Casts", Type = "casts", CreatedAt = h.Host.Clock.GetUtcNow() });
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.BadRequest), await ProblemAsync(await h.PostAsync($"/{AddonId}/delete-data", new { })));
        Assert.Equal((HttpStatusCode.Forbidden, ProblemCodes.InvalidCredentials),
            await ProblemAsync(await h.PostAsync($"/{AddonId}/delete-data", new { password = "wrong horse" })));
        Assert.Equal((HttpStatusCode.NotFound, "addon.not_found"),
            await ProblemAsync(await h.PostAsync("/org.example.unknown/delete-data", new { password = Password })));
        Assert.Equal((HttpStatusCode.Conflict, "addon.not_removed"),
            await ProblemAsync(await h.PostAsync("/org.example.loaded/delete-data", new { password = Password })));
        using (var inUse = await h.PostAsync($"/{AddonId}/delete-data", new { password = Password }))
        {
            Assert.Equal((HttpStatusCode.Conflict, "addon.data_in_use"), await ProblemAsync(inUse));
            Assert.Equal("The addon still has 1 library (casts) and no import sources. Delete the libraries and archive the import sources first.",
                (await JsonAsync(inUse)).GetProperty("detail").GetString());
        }
        await using (await h.Locks.TryAcquireAsync(JobLockKeys.AddonInstall("org.example.free"), Ct))
        {
            Assert.Equal((HttpStatusCode.Conflict, "addon.busy"),
                await ProblemAsync(await h.PostAsync("/org.example.free/delete-data", new { password = Password })));
        }

        await using var context = await h.Host.DbAsync(Ct);
        Assert.False(context.Jobs.Any(j => j.Kind == JobKinds.AddonDeleteData));
    }
}
