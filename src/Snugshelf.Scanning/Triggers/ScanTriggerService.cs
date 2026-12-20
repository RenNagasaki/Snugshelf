using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Scheduling;
using Snugshelf.Data;

namespace Snugshelf.Scanning.Triggers;

/// <summary>
/// Automatische Auslöser des Scans (ARCHITECTURE §5 „Auslöser“): Zeitplan <c>Library.ScanSchedule</c> (Voll-Scan) und
/// <c>FileSystemWatcher</c> (<c>Library:FileWatcher</c>, Teil-Scan des betroffenen Ordners, 30 s entprellt). Liest die
/// Bibliotheken jede Minute frisch, eine Änderung per <c>PUT /libraries/{id}</c> braucht deshalb kein Event.
/// Ein Hosted Service des Moduls statt eines <c>IScheduledTimer</c>: Module kennen den Host nicht (Layering), und der Plan
/// fasst <c>SnugshelfHost</c> nicht an. Er startet mit dem Host nach den Startschritten, verpasste Zeitpunkte holt er nicht nach.
/// </summary>
public sealed partial class ScanTriggerService(IServiceProvider services, TimeProvider time, ILogger<ScanTriggerService> logger) : BackgroundService
{
    internal static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan SyncInterval = TimeSpan.FromMinutes(1);

    private readonly FolderDebouncer _debouncer = new(time, FolderDebouncer.DefaultQuiet);
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.Ordinal);
    private bool _synced;

    /// <summary>Für Tests: Ordner, die gerade beobachtet werden.</summary>
    internal IReadOnlyCollection<string> WatchedFolders
    {
        get
        {
            lock (_watchers)
                return [.. _watchers.Keys];
        }
    }

    internal FolderDebouncer Debouncer => _debouncer;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        SnugshelfSettings settings;
        try
        {
            settings = services.GetRequiredService<SnugshelfSettings>();
        }
#pragma warning disable CA1031 // OpenAPI-Export beim Build: ohne gültige Einstellungen gibt es nichts zu planen.
        catch (Exception)
#pragma warning restore CA1031
        {
            return;
        }
        var zone = CronPlan.Zone(settings.Server.TimeZone);
        var checkedUntil = time.GetUtcNow();
        var lastSync = DateTimeOffset.MinValue;
        try
        {
            // One timer per round instead of PeriodicTimer: after a clock jump (FakeTimeProvider) PeriodicTimer fires
            // once per missed period, 91 days are 1,572,480 ticks at 5 s.
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(Tick, time, stoppingToken).ConfigureAwait(false);
                var now = time.GetUtcNow();
                if (now - lastSync >= SyncInterval)
                {
                    lastSync = now;
                    checkedUntil = await SyncAsync(settings, zone, checkedUntil, now, stoppingToken).ConfigureAwait(false);
                }
                await EnqueueAsync(_debouncer.TakeDue(), stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Herunterfahren: Ausstehende Ordner sofort einstellen, sonst gingen sie verloren (Queued übersteht den Neustart).
            using var flush = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await EnqueueAsync(_debouncer.TakeAll(), flush.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (_watchers)
            {
                foreach (var watcher in _watchers.Values)
                    watcher.Dispose();
                _watchers.Clear();
            }
        }
    }

    /// <summary>Fällige Zeitpläne einstellen, Watcher an die Bibliotheksordner anpassen. Gibt zurück, bis wann geprüft ist.</summary>
    internal async Task<DateTimeOffset> SyncAsync(SnugshelfSettings settings, TimeZoneInfo zone, DateTimeOffset checkedUntil, DateTimeOffset now, CancellationToken cancellationToken)
    {
        List<(Guid Id, string? Schedule, List<string> Folders)> libraries;
        try
        {
            var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var rows = await db.Libraries.AsNoTracking().Where(l => l.DeletingAt == null).Include(l => l.Folders)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            // Types without items and types not registered at this start (ADDONS.md 9.2) get no schedule and no watcher.
            var libraryTypes = services.GetRequiredService<ILibraryTypeRegistry>();
            libraries = [.. rows.Where(l => libraryTypes.Find(l.Type) is { HasItems: true })
                .Select(l => (l.Id, l.ScanSchedule, l.Folders.Select(f => f.Path).ToList()))];
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            if (_synced)
                LogSyncFailed(logger, e);
            return checkedUntil;
        }
        _synced = true;

        foreach (var library in libraries.Where(l => CronPlan.IsDue(l.Schedule, zone, checkedUntil, now)))
            await EnqueueAsync(library.Id, null, ScanTriggers.Schedule, cancellationToken).ConfigureAwait(false);

        var wanted = settings.Library.FileWatcher
            ? libraries.SelectMany(l => l.Folders.Select(f => (Folder: f, LibraryId: l.Id))).ToDictionary(x => x.Folder, x => x.LibraryId, StringComparer.Ordinal)
            : [];
        SyncWatchers(wanted);
        return now;
    }

    private void SyncWatchers(Dictionary<string, Guid> wanted)
    {
        lock (_watchers)
        {
            foreach (var path in _watchers.Keys.Where(p => !wanted.ContainsKey(p)).ToList())
            {
                _watchers[path].Dispose();
                _watchers.Remove(path);
            }
            foreach (var (path, libraryId) in wanted)
            {
                if (_watchers.ContainsKey(path) || !Directory.Exists(path))
                    continue;
                try
                {
                    var watcher = new FileSystemWatcher(path)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
                        InternalBufferSize = 64 * 1024,
                    };
                    watcher.Created += (_, e) => OnChange(libraryId, path, e.FullPath);
                    watcher.Changed += (_, e) => OnChange(libraryId, path, e.FullPath);
                    watcher.Deleted += (_, e) => OnChange(libraryId, path, e.FullPath);
                    watcher.Renamed += (_, e) =>
                    {
                        OnChange(libraryId, path, e.OldFullPath);
                        OnChange(libraryId, path, e.FullPath);
                    };
                    // Überlauf: Was fehlt, ist unbekannt, also den ganzen Bibliotheksordner (Teil-Scan, ohne Erst-Scan-Folgen).
                    watcher.Error += (_, _) => _debouncer.Touch(libraryId, path);
                    watcher.EnableRaisingEvents = true;
                    _watchers[path] = watcher;
                }
                catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
                {
                    // z. B. inotify-Grenze erreicht: Zeitplan und Webhook bleiben, der Watcher ist ohnehin nur ein Komfort.
                    LogWatcherFailed(logger, e, path);
                }
            }
        }
    }

    private void OnChange(Guid libraryId, string root, string changedPath)
    {
        if (WatchTarget(root, changedPath) is { } folder)
            _debouncer.Touch(libraryId, folder);
    }

    /// <summary>
    /// Welcher Ordner neu gelesen wird: der oberste Unterordner des Bibliotheksordners (Film- bzw. Serienordner), so fängt
    /// ein Teil-Scan auch neue Staffelordner. Punkt-Ordner (<c>.snugshelf-trash</c>, Teil-Downloads) lösen nichts aus.
    /// </summary>
    internal static string? WatchTarget(string root, string changedPath)
    {
        if (!ScanScope.Contains(root, changedPath) || changedPath == root)
            return null;
        var relative = Path.GetRelativePath(root, changedPath);
        var segments = relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(s => s.StartsWith('.')))
            return null;
        // Direkt im Bibliotheksordner: ein (neuer) Ordner ist selbst das Ziel, eine Datei oder ein gelöschter Eintrag der ganze Ordner.
        if (segments.Length == 1)
            return Directory.Exists(changedPath) ? changedPath : root;
        return Path.Combine(root, segments[0]);
    }

    private async Task EnqueueAsync(IReadOnlyList<(Guid LibraryId, IReadOnlyList<string> Folders)> due, CancellationToken cancellationToken)
    {
        foreach (var (libraryId, folders) in due)
            await EnqueueAsync(libraryId, folders, ScanTriggers.Watcher, cancellationToken).ConfigureAwait(false);
    }

    private async Task EnqueueAsync(Guid libraryId, IReadOnlyList<string>? folders, string trigger, CancellationToken cancellationToken)
    {
        try
        {
            var scheduler = services.GetRequiredService<IJobScheduler>();
            await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.Scan, JobTargetTypes.Library, libraryId, new ScanJobParameters(folders, trigger)),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogEnqueueFailed(logger, e, libraryId);
        }
    }

    public override void Dispose()
    {
        lock (_watchers)
        {
            foreach (var watcher in _watchers.Values)
                watcher.Dispose();
            _watchers.Clear();
        }
        base.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scan triggers could not read the libraries")]
    private static partial void LogSyncFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "File watcher for {Path} could not be started")]
    private static partial void LogWatcherFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not queue a scan of library {LibraryId}")]
    private static partial void LogEnqueueFailed(ILogger logger, Exception exception, Guid libraryId);
}
