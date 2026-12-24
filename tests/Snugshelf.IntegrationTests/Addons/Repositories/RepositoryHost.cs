using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Org.BouncyCastle.Crypto.Parameters;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.Downloads;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Addons.Repositories;
using Snugshelf.Server.Tests.Addons.Packages;

using Snugshelf.Server.Tests.Addons.Downloads;

namespace Snugshelf.IntegrationTests.Addons.Repositories;

/// <summary>
/// A host with the repository services, a fake address check (host names mapped to addresses) and a fake primary
/// handler serving index files by URL. <see cref="IndexUrl"/> resolves to a private address, as an admin may enter it.
/// </summary>
public sealed class RepositoryHost : IAsyncDisposable
{
    public const string IndexUrl = "https://repo.example.org/index.json";
    public const string SecondIndexUrl = "https://second.example.org/index.json";

    private RepositoryHost(TestDatabase database, TestHost host, FakeAddonWeb web)
    {
        Database = database;
        Host = host;
        Web = web;
    }

    public TestDatabase Database { get; }

    public TestHost Host { get; }

    public FakeAddonWeb Web { get; }

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public T Service<T>()
        where T : notnull => Host.Services.GetRequiredService<T>();

    public string AddonsRoot => Path.Combine(Database.Root, "config", AddonLoader.FolderName);

    public static async Task<RepositoryHost> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var web = new FakeAddonWeb();
        var addresses = new FakeAddressCheck();
        addresses.Hosts["repo.example.org"] = [IPAddress.Parse("192.168.1.10")];
        addresses.Hosts["second.example.org"] = [IPAddress.Parse("93.184.216.34")];
        var host = await database.StartHostAsync(s =>
        {
            s.AddAddonRepositories();
            s.Replace(ServiceDescriptor.Singleton<IAddonAddressCheck>(addresses));
            s.AddHttpClient(AddonDownloader.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => web);
        }, Ct);
        Assert.Equal(0, host.ExitCode);
        return new RepositoryHost(database, host, web);
    }

    public Task<SnugshelfDbContext> DbAsync() => Service<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);

    public async Task<Guid> AddUserAsync()
    {
        await using var db = await DbAsync();
        var name = "u" + Guid.NewGuid().ToString("N")[..8];
        var user = new User { Name = name, NameKey = User.NormalizeName(name), Role = UserRole.Admin, CreatedAt = DateTimeOffset.UtcNow };
        db.Users.Add(user);
        await db.SaveChangesAsync(Ct);
        return user.Id;
    }

    /// <summary>An <c>AddonState</c> row; <paramref name="folder"/> creates its installed version folder.</summary>
    public async Task<AddonState> AddStateAsync(string addonId, string installed, string? pending = null, bool removePending = false, bool folder = true)
    {
        if (folder)
            Directory.CreateDirectory(Path.Combine(AddonsRoot, addonId, installed));
        await using var db = await DbAsync();
        var row = new AddonState
        {
            AddonId = addonId,
            InstalledVersion = installed,
            PendingVersion = pending,
            RemovePending = removePending,
            Enabled = true,
            Status = AddonStatus.Loaded,
            UnsignedConfirmed = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        db.AddonStates.Add(row);
        await db.SaveChangesAsync(Ct);
        return row;
    }

    public async Task<AddonState> StateAsync(string addonId)
    {
        await using var db = await DbAsync();
        return await db.AddonStates.AsNoTracking().SingleAsync(a => a.AddonId == addonId, Ct);
    }

    public async Task<List<AdminNotice>> NoticesAsync(string code)
    {
        await using var db = await DbAsync();
        return await db.AdminNotices.AsNoTracking().Where(n => n.Code == code).OrderBy(n => n.Scope).ToListAsync(Ct);
    }

    public async Task<List<SecurityAudit>> AuditsAsync(SecurityAuditKind kind)
    {
        await using var db = await DbAsync();
        return (await db.SecurityAudits.AsNoTracking().ToListAsync(Ct)).Where(a => a.Kind == kind).ToList();
    }

    /// <summary>Adds the repository at <paramref name="url"/> (its index must be served) and returns its id.</summary>
    public async Task<Guid> AddRepositoryAsync(string url = IndexUrl)
    {
        var added = await Service<IAddonRepositoryService>().AddAsync(url, await AddUserAsync(), null, Ct);
        Assert.Null(added.Problem);
        return added.Value!.Repository.Id;
    }

    /// <summary>Runs <c>addon-update-check</c> through the scheduler and returns the finished job.</summary>
    public async Task<Job> RunUpdateCheckAsync()
    {
        var queued = await Service<IJobScheduler>().EnqueueAsync(new JobRequest(JobKinds.AddonUpdateCheck), Ct);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            await using var db = await DbAsync();
            var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == queued.JobId, Ct);
            if (job.State == JobState.Succeeded)
                return job;
            if (job.State is JobState.Failed or JobState.Interrupted || DateTime.UtcNow > deadline)
                Assert.Fail($"Job {job.Kind} is {job.State} ({job.Error})\n{Host.Messages}");
            await Task.Delay(20, Ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        Database.Dispose();
    }
}

/// <summary>Builders of repository indexes (ADDONS.md 7.2) with BouncyCastle test keys.</summary>
public static class TestIndexes
{
    public static object Key(string id, Ed25519PrivateKeyParameters key) => new { id, ed25519 = TestPackages.PublicKey(key) };

    public static object Entry(string id, string version, string contract = ">=1.0 <2", string? minServerVersion = null, string? signatureKey = null,
        string? url = null) =>
        new
        {
            id,
            version,
            contract,
            minServerVersion,
            url = url ?? $"https://repo.example.org/pkg/{id}-{version}.snugaddon",
            sha256 = new string('a', 64),
            size = 1234,
            signatureKey,
        };

    public static byte[] Index(string name, object[] keys, params object[] addons) =>
        JsonSerializer.SerializeToUtf8Bytes(new { name, publisherKeys = keys, addons });
}
