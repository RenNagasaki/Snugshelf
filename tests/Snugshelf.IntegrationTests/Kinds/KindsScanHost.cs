using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Cleanup.ArrDelete;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.Scanning;
using Snugshelf.Scanning.Probing;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Kinds;

/// <summary>
/// A host with <see cref="TestLibraryTypes.Handlers"/>, a fake clock, fake ffprobe, no watcher and a <c>metadata-refresh</c>
/// that does nothing, so the tests see what the scan wrote. Scans run directly through <see cref="LibraryScanner"/>.
/// </summary>
internal sealed class KindsScanHost : IAsyncDisposable
{
    private readonly TestDatabase _db;

    private KindsScanHost(TestDatabase db, TestHost host, FakeTimeProvider time)
    {
        _db = db;
        Host = host;
        Time = time;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public TestHost Host { get; }

    public FakeTimeProvider Time { get; }

    public static async Task<KindsScanHost> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var time = new FakeTimeProvider(ScanHarness.Start);
        var host = await TestHost.StartAsync(db.Root, db.Settings(("Library:FileWatcher", "false")), Ct, s =>
        {
            s.AddTestAuth();
            s.AddSingleton<TimeProvider>(time);
            s.AddSingleton<IMediaProbe>(new FakeProbe());
            s.AddSingleton<IJobHandler>(new NoJob(JobKinds.MetadataRefresh));
        }, TestLibraryTypes.Handlers);
        Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
        return new KindsScanHost(db, host, time);
    }

    public string Folder(string name)
    {
        var path = Path.Combine(_db.Root, "media", name);
        Directory.CreateDirectory(path);
        return path;
    }

    public async Task<SnugshelfDbContext> ContextAsync() =>
        await Host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);

    public async Task<Library> CreateLibraryAsync(string type, string folder, string settings = "{}")
    {
        await using var db = await ContextAsync();
        var library = new Library { Name = "lib-" + Guid.NewGuid().ToString("N")[..6], Type = type, Settings = settings, CreatedAt = Time.GetUtcNow() };
        library.Folders.Add(new LibraryFolder { Path = folder });
        db.Libraries.Add(library);
        await db.SaveChangesAsync(Ct);
        return library;
    }

    public Task<ScanSummary> ScanAsync(Guid libraryId) =>
        Host.Services.GetRequiredService<LibraryScanner>().RunAsync(libraryId, new ScanJobParameters(null, ScanTriggers.Manual), _ => { }, Ct);

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        _db.Dispose();
    }
}
