using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.DataDeletion;
using Snugshelf.Server.Addons.FirstParty;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Jobs;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests.Addons.Packages;
using static Snugshelf.IntegrationTests.Addons.DataDeletion.DataDeletionHost;

namespace Snugshelf.IntegrationTests.Addons.DataDeletion;

/// <summary>
/// Delete data of a retired first-party addon (work package scope items 8 and 9 of <c>m8-first-party-packaging</c>): its
/// kept folder does not refuse the check, and the job deletes it together with the rows; a first-party row a bundled file
/// still names, or one that is not missing, keeps the folder rule (both providers).
/// </summary>
public sealed class FirstPartyDataDeletionTests(PostgresFixture postgres)
{
    private const string Retired = "snugshelf.retired";
    private const string Named = "snugshelf.named";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class StaticBundle(FirstPartyBundleContents contents) : IFirstPartyBundle
    {
        public Task<FirstPartyBundleContents> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(contents);
    }

    private static Task<DataDeletionHost> StartNamingAsync(DatabaseKind kind, PostgresFixture postgres) =>
        StartAsync(kind, postgres, s => s.Replace(ServiceDescriptor.Singleton<IFirstPartyBundle>(new StaticBundle(new FirstPartyBundleContents(
            TestPackages.TrustedKey(TestPackages.Key(43)), [],
            [new FirstPartyInvalidFile("named.snugaddon", Named, "The bundled package is not a valid zip.")])))));

    /// <summary>A version folder <c>1.0.0</c> of <paramref name="addonId"/> with a manifest and a nested file.</summary>
    private static string AddVersionFolder(DataDeletionHost host, string addonId)
    {
        var version = Path.Combine(host.AddonsRoot, addonId, "1.0.0");
        Directory.CreateDirectory(Path.Combine(version, "wwwroot"));
        File.WriteAllText(Path.Combine(version, "addon.json"), $$"""{"id":"{{addonId}}","version":"1.0.0"}""");
        File.WriteAllText(Path.Combine(version, "wwwroot", "index.js"), "export {};");
        return version;
    }

    private static async Task SeedDataAsync(DataDeletionHost host, string addonId)
    {
        await using var db = await host.ContextAsync();
        db.AddonData.Add(AddonData.Create(addonId, AddonDataScope.Global, "k", "1", T0));
        db.AdminNotices.Add(new AdminNotice { Code = "addon.update_failed", Scope = addonId, Message = "m", CreatedAt = T0, LastSeenAt = T0 });
        await db.SaveChangesAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_retired_first_party_addon_with_its_folder_answers_its_row(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var row = await host.AddStateAsync(Retired);
        AddVersionFolder(host, Retired);

        var outcome = await host.Deletion.CheckAsync(Retired, Ct);

        Assert.Equal(new AddonDataDeletionTarget(row.Id, Retired), outcome.Value);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_first_party_addon_a_bundled_file_names_or_that_is_not_missing_keeps_the_folder_rule(DatabaseKind kind)
    {
        await using var host = await StartNamingAsync(kind, postgres);
        await host.AddStateAsync(Named);
        await host.AddStateAsync(Retired, AddonStatus.Disabled);
        AddVersionFolder(host, Named);
        AddVersionFolder(host, Retired);

        var named = await host.Deletion.CheckAsync(Named, Ct);
        var disabled = await host.Deletion.CheckAsync(Retired, Ct);

        Assert.Equal((409, AddonInstallErrors.NotRemoved), (named.Problem!.Status, named.Problem.Code));
        Assert.Equal((409, AddonInstallErrors.NotRemoved), (disabled.Problem!.Status, disabled.Problem.Code));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_job_deletes_the_rows_and_the_folder_of_a_retired_first_party_addon(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var row = await host.AddStateAsync(Retired);
        await host.AddStateAsync(Other, AddonStatus.Loaded);
        await SeedDataAsync(host, Retired);
        await SeedDataAsync(host, Other);
        AddVersionFolder(host, Retired);
        var otherFolder = AddVersionFolder(host, Other);

        var job = await host.RunAsync(new AddonDataDeletionTarget(row.Id, Retired));

        var result = JobResults.Read(job.Result)!;
        Assert.Equal((1L, 1L, 1L), (result["addon-data"], result["admin-notices"], result["addon-state"]));
        Assert.False(Directory.Exists(Path.Combine(host.AddonsRoot, Retired)));
        Assert.True(File.Exists(Path.Combine(otherFolder, "addon.json")));
        await using (var db = await host.ContextAsync())
        {
            Assert.Equal([Other, .. AddonFixtures.FirstPartyIds], await db.AddonStates.OrderBy(a => a.AddonId).Select(a => a.AddonId).ToListAsync(Ct));
            Assert.Equal([Other], await db.AddonData.Select(d => d.AddonId).ToListAsync(Ct));
            Assert.Equal([Other], await db.AdminNotices.Where(n => n.Code == "addon.update_failed").Select(n => n.Scope).ToListAsync(Ct));
        }
        var audit = Assert.Single(await host.AuditsAsync());
        var detail = JsonNode.Parse(audit.Detail)!;
        Assert.Equal((host.Host.AdminId, Retired, true, 1), (audit.ActorId, (string?)detail["addonId"], (bool?)detail["complete"], (int?)detail["counts"]!["addon-data"]));
        await using var free = await host.Locks.TryAcquireAsync(JobLockKeys.AddonInstall(Retired), Ct);
        Assert.NotNull(free);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_folder_that_cannot_be_deleted_fails_the_job_before_any_row_and_a_rerun_completes(DatabaseKind kind)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("the case is set up with Unix file modes");
            return;
        }
        // root ignores file permissions (CI containers), there chmod cannot make the deletion fail.
        Assert.SkipWhen(UnixIdentity.Current() is { Uid: 0 }, "root ignores file permissions");
        await using var host = await StartAsync(kind, postgres);
        var row = await host.AddStateAsync(Retired);
        await SeedDataAsync(host, Retired);
        var locked = Path.Combine(AddVersionFolder(host, Retired), "wwwroot");
        var target = new AddonDataDeletionTarget(row.Id, Retired);
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        Job failed;
        try
        {
            failed = await host.RunAsync(target, JobState.Failed);
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Assert.Equal((JobErrors.Unexpected, 0L), (failed.Error, JobResults.Read(failed.Result)!["addon-state"]));
        await using (var db = await host.ContextAsync())
        {
            Assert.Equal(1, await db.AddonStates.CountAsync(a => a.AddonId == Retired, Ct));
            Assert.Equal(1, await db.AddonData.CountAsync(d => d.AddonId == Retired, Ct));
            Assert.Equal(1, await db.AdminNotices.CountAsync(n => n.Scope == Retired, Ct));
        }
        Assert.Empty(await host.AuditsAsync());
        Assert.True(File.Exists(Path.Combine(locked, "index.js")));

        var rerun = await host.RunAsync(target);

        Assert.Equal(1L, JobResults.Read(rerun.Result)!["addon-state"]);
        Assert.False(Directory.Exists(Path.Combine(host.AddonsRoot, Retired)));
        await using (var db = await host.ContextAsync())
            Assert.Equal(0, await db.AddonStates.CountAsync(a => a.AddonId == Retired, Ct));
        Assert.True((bool)JsonNode.Parse(Assert.Single(await host.AuditsAsync()).Detail)!["complete"]!);
    }
}
