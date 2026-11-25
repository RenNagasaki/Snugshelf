using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Actions;
using Snugshelf.Cleanup.Actions.Files;
using Snugshelf.Cleanup.Runs;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Libraries;

namespace Snugshelf.IntegrationTests.Cleanup.Actions;

/// <summary>Dateisystem mit einstellbaren Fehlern (Systemgrenze), sonst das echte.</summary>
internal sealed class FaultyFileSystem : ILibraryFileSystem
{
    private readonly LibraryFileSystem _real = new();

    /// <summary>Ergebnis für <see cref="RenameNoReplace"/> statt des echten Aufrufs, z. B. EXDEV.</summary>
    public LibraryFileResult? RenameFault { get; set; }

    public LibraryFileResult? DeleteFault { get; set; }

    public bool ReadOnly { get; set; }

    public bool FolderExists(string path) => _real.FolderExists(path);

    public bool IsReadOnly(string folder) => ReadOnly || _real.IsReadOnly(folder);

    public bool Exists(string path) => _real.Exists(path);

    public LibraryFileOutcome DeleteFile(string path) => DeleteFault is { } fault ? new LibraryFileOutcome(fault, "fault") : _real.DeleteFile(path);

    public LibraryFileOutcome CreateDirectory(string path) => _real.CreateDirectory(path);

    public bool DeleteEmptyDirectory(string path) => _real.DeleteEmptyDirectory(path);

    public LibraryFileOutcome RenameNoReplace(string source, string target) =>
        RenameFault is { } fault ? new LibraryFileOutcome(fault, "fault") : _real.RenameNoReplace(source, target);
}

/// <summary>
/// Scan ohne Wirkung: Die Aktions-Tests prüfen Dateisystem und Lösch-Tabellen, der Teil-Scan nach jedem Schritt soll ihnen
/// Items und Versionen nicht unter den Füßen entfernen (der Scanner-Teil steht in <c>CleanupScanTests</c> und <c>TrashTests</c>).
/// </summary>
internal sealed class IdleScanHandler : IJobHandler
{
    public string Kind => JobKinds.Scan;

    public Task RunAsync(IJobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Eine Datei eines Test-Items.</summary>
internal sealed record ActionFile(Guid Id, string Path, Guid FolderId, long Size);

/// <summary>
/// Aufbau der Aktions-Tests (Plan <c>m4-actions</c>): Host auf frischer DB, Bibliothek mit echten Ordnern, Items mit echten
/// Dateien, Kandidaten in <c>Executing</c> über <see cref="ICleanupCandidates"/>, Ausführung nur über <see cref="CleanupStepLoop"/>.
/// </summary>
internal sealed class ActionFixture : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ActionFixture(ItemHost host, Guid libraryId, IReadOnlyList<(Guid Id, string Path)> folders, CleanupRule rule, FaultyFileSystem files)
    {
        Host = host;
        LibraryId = libraryId;
        Folders = folders;
        Rule = rule;
        Files = files;
    }

    public ItemHost Host { get; }

    public Guid LibraryId { get; }

    public IReadOnlyList<(Guid Id, string Path)> Folders { get; }

    public CleanupRule Rule { get; }

    public FaultyFileSystem Files { get; }

    public IServiceProvider Services => Host.Host.Services;

    public ICleanupAction Action => Services.GetRequiredService<CleanupActionRegistry>().For(Rule.Action);

    public static async Task<ActionFixture> StartAsync(DatabaseKind kind, PostgresFixture postgres, CleanupAction action, int folderCount = 1)
    {
        var files = new FaultyFileSystem();
        var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            s.AddSingleton<ILibraryFileSystem>(files);
            s.AddSingleton<IJobHandler, IdleScanHandler>();
        });
        var paths = Enumerable.Range(0, folderCount).Select(i => host.Folder("disk" + i)).ToArray();
        var response = await host.SendAsync(HttpMethod.Post, "/libraries", new { name = "Movies", type = LibraryTypeNames.Movies, folders = paths });
        var library = await host.ReadAsync<LibraryView>(response, HttpStatusCode.Created);
        await host.WaitForIdleAsync(JobKinds.Scan);
        var now = DateTimeOffset.UtcNow.AddDays(-1);
        var rule = new CleanupRule
        {
            Name = "Old", NameKey = User.NormalizeName("Old"), DryRun = false, GraceDays = 0, Action = action, Scope = CleanupScope.Movie,
            CreatedAt = now, ChangedAt = now,
        };
        List<(Guid, string)> folders;
        await using (var db = await host.ContextAsync())
        {
            db.CleanupRules.Add(rule);
            await db.SaveChangesAsync(Ct);
            folders = [.. (await db.LibraryFolders.Where(f => f.LibraryId == library.Id).ToListAsync(Ct))
                .OrderBy(f => f.Path, StringComparer.Ordinal).Select(f => (f.Id, f.Path))];
        }
        return new ActionFixture(host, library.Id, folders, rule, files);
    }

    /// <summary>Legt die Dateien an (Pfad relativ zum Ordner <paramref name="folder"/>) und ein Item mit einer Version dazu.</summary>
    public async Task<(Guid ItemId, List<ActionFile> Files)> AddMovieAsync(string title, params (int Folder, string Relative)[] relativeFiles)
    {
        var now = DateTimeOffset.UtcNow;
        var item = new Item
        {
            LibraryId = LibraryId, Kind = ItemKind.Movie, Title = title, SortTitle = title, AddedAt = now, AddedAtSource = AddedAtSource.Scan,
            CreatedAt = now, UpdatedAt = now,
        };
        var version = new MediaVersion { ItemId = item.Id };
        var result = new List<ActionFile>();
        await using var db = await Host.ContextAsync();
        db.AddRange(item, version);
        foreach (var (folder, relative) in relativeFiles)
        {
            var (folderId, root) = Folders[folder];
            var path = Path.Combine(root, relative);
            Write(path, title + relative);
            var file = new MediaFile { MediaVersionId = version.Id, Path = path, MTime = now, Size = new FileInfo(path).Length, LibraryFolderId = folderId };
            db.Add(file);
            result.Add(new ActionFile(file.Id, path, folderId, file.Size));
        }
        await db.SaveChangesAsync(Ct);
        return (item.Id, result);
    }

    public static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    /// <summary>Neuer Kandidat am Item mit eigenem Lauf, schon <c>Executing</c>.</summary>
    public async Task<CleanupExecution> ExecutingAsync(Guid itemId)
    {
        var candidates = Services.GetRequiredService<ICleanupCandidates>();
        var now = DateTimeOffset.UtcNow;
        var run = new CleanupRun { RuleId = Rule.Id, StartedAt = now };
        await using var db = await Host.ContextAsync();
        db.CleanupRuns.Add(run);
        await db.SaveChangesAsync(Ct);
        var rule = await db.CleanupRules.SingleAsync(r => r.Id == Rule.Id, Ct);
        await candidates.CreateOrMergeAsync(db, rule, [new CleanupMatch(itemId, null, LibraryId, "x", 1, [], [])], now.AddDays(-1), Ct);
        await db.SaveChangesAsync(Ct);
        var id = await db.CleanupCandidates.Where(c => c.ItemId == itemId && c.State == CleanupCandidateState.Pending).Select(c => c.Id).SingleAsync(Ct);
        await candidates.BeginExecutingAsync(db, id, run.Id, now, Ct);
        await db.SaveChangesAsync(Ct);
        return new CleanupExecution(id, itemId, null, LibraryId, CleanupScope.Movie, CleanupStep.None, []);
    }

    /// <summary>Plan wie der Lauf, dann die Schritt-Schleife.</summary>
    public async Task<CleanupStepLoopResult> RunAsync(CleanupExecution execution)
    {
        var plan = await Action.PrepareAsync(execution, Ct);
        return await Services.GetRequiredService<CleanupStepLoop>().ExecuteAsync(Action, execution, plan, Ct);
    }

    public CleanupStepLoop Loop() => Services.GetRequiredService<CleanupStepLoop>();

    public async Task<CleanupCandidate> CandidateAsync(Guid id)
    {
        await using var db = await Host.ContextAsync();
        return await db.CleanupCandidates.AsNoTracking().SingleAsync(c => c.Id == id, Ct);
    }

    public async Task<List<TrashEntry>> TrashAsync()
    {
        await using var db = await Host.ContextAsync();
        return await db.TrashEntries.AsNoTracking().OrderBy(e => e.Id).ToListAsync(Ct);
    }

    public async Task<SnugshelfDbContext> ContextAsync() => await Host.ContextAsync();

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}
