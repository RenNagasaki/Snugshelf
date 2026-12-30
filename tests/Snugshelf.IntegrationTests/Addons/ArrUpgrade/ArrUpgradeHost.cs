using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Addons.VideoUpgrade;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Tests.Shared.FirstParty;

namespace Snugshelf.IntegrationTests.Addons.ArrUpgrade;

/// <summary>
/// One database and one set of fake Sonarr and Radarr instances, started by a row of images: the new one with the real
/// package of <c>snugshelf.arr</c>, or the previous one, simulated by the bundle without it plus
/// <see cref="PreviousArrServices"/>. Every start is an hour after the last one and its clock stands, so the sync timers
/// never run by themselves; scans and metadata refreshes do nothing.
/// </summary>
internal sealed class ArrUpgradeHost : IDisposable
{
    private static readonly TestFirstPartyBundle PreviousBundle = new(TestFirstPartyBundle.FoldersWithout(AddonFixtures.ArrId));

    private DateTimeOffset _now = OldArrData.SeededAt;

    private ArrUpgradeHost(TestDatabase db)
    {
        Db = db;
        Arr.UseSharedFolderFixtures();
        foreach (var scenario in Arr.Scenarios.Values)
        {
            scenario.Mappings["/movies"] = OldArrData.MoviesFolder(db.Root);
            scenario.Mappings["/tv"] = OldArrData.TvFolder(db.Root);
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public TestDatabase Db { get; }

    public FakeArrHandler Arr { get; } = new();

    /// <summary>The previous image ran, stored <see cref="OldArrData"/> and stopped, by default after it deleted the first file of Dune.</summary>
    public static async Task<(ArrUpgradeHost Host, OldArrData Old)> CreateOldAsync(DatabaseKind kind, PostgresFixture postgres, bool midDeletion = true)
    {
        var host = new ArrUpgradeHost(await TestDatabase.CreateAsync(kind, postgres, Ct));
        var root = host.Db.Root;
        Directory.CreateDirectory(OldArrData.TvFolder(root));
        Directory.CreateDirectory(Path.GetDirectoryName(OldArrData.File2160(root))!);
        await File.WriteAllTextAsync(OldArrData.File2160(root), "media", Ct);
        host.Arr.Scenarios["radarr.test"].MovieFiles.Clear();
        var old = await host.StartPreviousAsync(h => OldArrData.SeedAsync(h, midDeletion));
        Assert.Empty(host.Arr.Log);
        return (host, old);
    }

    /// <summary>The new image; without <paramref name="cleanupRuns"/> the queued cleanup runs end without doing anything.</summary>
    public Task<T> StartNewAsync<T>(Func<ItemHost, Task<T>> read, bool cleanupRuns = true) =>
        StartAsync(TestFirstPartyBundle.Default, read, cleanupRuns ? null : NoCleanupRuns);

    public Task<T> StartPreviousAsync<T>(Func<ItemHost, Task<T>> read) => StartAsync(PreviousBundle, read, s =>
    {
        PreviousArrServices.Add(s);
        NoCleanupRuns(s);
    });

    private static void NoCleanupRuns(IServiceCollection services) => services.AddSingleton<IJobHandler>(new Cleanup.ArrDelete.NoJob(JobKinds.CleanupRun));

    private async Task<T> StartAsync<T>(TestFirstPartyBundle bundle, Func<ItemHost, Task<T>> read, Action<IServiceCollection>? services)
    {
        _now = _now.AddHours(1);
        var host = await AddonFixtures.StartAsync(Db, s =>
        {
            s.UseFirstPartyBundle(bundle);
            s.UseArr(Arr);
            s.AddSingleton<TimeProvider>(new FakeTimeProvider(_now));
            s.AddSingleton<IJobHandler>(new Cleanup.ArrDelete.NoJob(JobKinds.Scan));
            s.AddSingleton<IJobHandler>(new Cleanup.ArrDelete.NoJob(JobKinds.MetadataRefresh));
            services?.Invoke(s);
        }, ("Library:FileWatcher", "false"));
        try
        {
            await host.WaitForIdleAsync(JobKinds.CleanupRun);
            return await read(host);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    public Task<DatabaseRows> RowsAsync() => DatabaseRows.ReadAsync(Db);

    /// <summary>The requests the instances got since the last call, with host and in order.</summary>
    public IReadOnlyList<string> TakeRequests()
    {
        Cleanup.ArrDelete.ArrD20.AssertNeverDeletesEntriesWithFiles(Arr.Log);
        IReadOnlyList<string> requests = [.. Arr.Log.Select(r => r.WithHost)];
        Arr.Log.Clear();
        return requests;
    }

    /// <summary>The addon row as <c>status reason</c>, <c>no row</c> without one.</summary>
    public async Task<string> AddonAsync()
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        var row = await context.AddonStates.AsNoTracking().SingleOrDefaultAsync(a => a.AddonId == "snugshelf.arr", Ct);
        return row is null ? "no row" : $"{row.Status} {row.Reason}".TrimEnd();
    }

    /// <summary>Every rule as name, dry run and the code that disarmed it.</summary>
    public async Task<IReadOnlyList<(string Name, bool DryRun, string? Code)>> RulesAsync()
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        var rules = await context.CleanupRules.AsNoTracking().OrderBy(r => r.Name).ToListAsync(Ct);
        return [.. rules.Select(r => (r.Name, r.DryRun, r.DryRunReason))];
    }

    public async Task<IReadOnlyList<string>> NoticesAsync()
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        return [.. (await context.AdminNotices.AsNoTracking().ToListAsync(Ct)).Select(n => $"{n.Code}|{n.Scope}").Order(StringComparer.Ordinal)];
    }

    /// <summary>Every request as <c>title status entry code</c>.</summary>
    public async Task<IReadOnlyList<string>> RequestsAsync()
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        var requests = await context.MediaRequests.AsNoTracking().OrderBy(r => r.Title).ToListAsync(Ct);
        return [.. requests.Select(r => $"{r.Title} {r.Status} {r.ExternalEntryKey ?? "-"} {r.FailureCode ?? "-"}")];
    }

    /// <summary>What a webhook call with <paramref name="secret"/> answers, as status and body or problem code.</summary>
    public static async Task<(HttpStatusCode Status, string Answer)> HookAsync(ItemHost host, Guid instance, string secret)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/hooks/arr/{instance:D}")
        {
            Content = new StringContent("""{"eventType":"Test"}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("arr:" + secret)));
        using var response = await host.Client.SendAsync(request, Ct);
        return (response.StatusCode, response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(Ct) : await ItemHost.CodeAsync(response));
    }

    /// <summary>"Delete data" of the addon as an admin confirms it, and the job it queued at its end.</summary>
    public static async Task<Job> DeleteDataAsync(ItemHost host, JobState end)
    {
        const string password = "correct horse";
        await using (var context = await host.ContextAsync())
        {
            var hash = host.Host.Services.GetRequiredService<IPasswordHasher>().Hash(password);
            await context.Users.Where(u => u.Id == host.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.PasswordHash, hash), Ct);
        }
        using var response = await host.SendAsync(HttpMethod.Post, "/addons/snugshelf.arr/delete-data", new { password });
        return await host.WaitForJobAsync((await host.ReadAsync<Server.Api.JobAccepted>(response, HttpStatusCode.Accepted)).JobId, end);
    }

    public void Dispose() => Db.Dispose();
}
