using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;
using Snugshelf.Data.Items;
using Snugshelf.Data.LiveTv;
using Snugshelf.Data.Playback;
using Snugshelf.Scanning.Chapters;
using Snugshelf.Scanning.Clips;
using Snugshelf.Scanning.Discovery;
using Snugshelf.Scanning.Probing;

namespace Snugshelf.Scanning;

/// <summary>Zähler eines Scans, im Log und für Tests.</summary>
public sealed record ScanSummary(int Added, int Changed, int Missing, int Reappeared, int ItemsRemoved, int ItemsReactivated, int Skipped)
{
    /// <summary>Neue Grabsteine für Versionen (D75, <c>MediaVersionTombstones</c>).</summary>
    public int VersionsRemoved { get; init; }

    /// <summary>Bestehende Versionen, die als Teil in eine andere eingegangen sind (D88) und dabei Grabstein wurden.</summary>
    public int PartsJoined { get; init; }

    /// <summary>New files the library type could not place (it threw or answered an invalid level chain); not imported.</summary>
    public int ParseErrors { get; init; }

    /// <summary>The library's type is not registered at this start (ADDONS.md 9.2): the scan did nothing.</summary>
    public bool TypeUnavailable { get; init; }
}

/// <summary>Fehlercodes des Jobs <c>scan</c> in <c>Job.Error</c>.</summary>
public static class ScanErrors
{
    /// <summary>Wie <c>LibraryService.NotFoundCode</c>.</summary>
    public const string LibraryNotFound = "library.not_found";

    /// <summary>Wie <c>LibraryService.DeletingCode</c>: Die Bibliothek wurde gelöscht, während der Scan wartete (Review E-2).</summary>
    public const string LibraryDeleting = "library.deleting";

    public const string InvalidTarget = "scan.invalid_target";

    /// <summary>Massenverlust-Schutz (ARCHITECTURE §5): Der Scan hat nichts geschrieben, ein Admin-Hinweis nennt die Zahlen.</summary>
    public const string MassLoss = "scan.mass_loss";

    /// <summary>Code des Admin-Hinweises für einen fehlenden (nicht eingehängten) Bibliotheksordner.</summary>
    public const string FolderUnavailable = "scan.folder_unavailable";
}

/// <summary>
/// Ein Scan einer Bibliothek (ARCHITECTURE §5): Discover, Parse über den Typ-Handler, ffprobe, externe Untertitel,
/// <c>AddedAt</c>-Rangfolge, Missing-Handling mit Frist und Massenverlust-Schutz. Hält <c>scan:{libraryId}</c> den ganzen Lauf.
/// Erst wird nur gelesen (Platte und DB), dann geprüft, dann in Paketen geschrieben: Bricht der Massenverlust-Schutz ab,
/// ist nichts geändert. Nach jedem Paket <see cref="ItemsScanned"/> (nach dem Commit).
/// </summary>
public sealed partial class LibraryScanner(
    IDbContextFactory<SnugshelfDbContext> contexts,
    ILibraryTypeRegistry libraryTypes,
    IMediaProbe probe,
    IJobLock locks,
    IEventBus events,
    ClipTagService clips,
    IServiceProvider services,
    TimeProvider time,
    IItemKinds kinds,
    ILogger<LibraryScanner> logger)
{
    /// <summary>Dateien je Schreibpaket. Klein genug, dass SQLite-Leser nicht lange warten.</summary>
    public const int BatchSize = 100;

    private static readonly int ProbeParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    private IServiceProvider Services => services;

    private ILogger Logger => logger;

    private IMediaProbe Probe => probe;

    private IEventBus Events => events;

    private ClipTagService Clips => clips;

    private IItemKinds Kinds => kinds;

    public async Task<ScanSummary> RunAsync(Guid libraryId, ScanJobParameters parameters, Action<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(progress);
        var settings = services.GetRequiredService<SnugshelfSettings>().Library;
        await using var held = await locks.AcquireAllAsync([JobLockKeys.Scan(libraryId)], cancellationToken).ConfigureAwait(false);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // Erst nach dem Lock lesen: library-delete kann davor gelaufen sein (Review E-2).
        var library = await db.Libraries.Include(l => l.Folders).SingleOrDefaultAsync(l => l.Id == libraryId, cancellationToken).ConfigureAwait(false)
            ?? throw new JobFailedException(ScanErrors.LibraryNotFound);
        if (library.DeletingAt is not null)
            throw new JobFailedException(ScanErrors.LibraryDeleting);
        if (libraryTypes.Find(library.Type) is not { } handler)
        {
            LogTypeUnavailable(logger, library.Id, library.Type);
            return new ScanSummary(0, 0, 0, 0, 0, 0, 0) { TypeUnavailable = true };
        }
        if (!handler.HasItems)
            return new ScanSummary(0, 0, 0, 0, 0, 0, 0);

        var fullScan = parameters.Folders is null;
        var roots = ScanScope.Resolve(library.Folders, parameters.Folders);
        var run = new Run(this, db, library, handler, settings, time.GetUtcNow(), fullScan, progress, parameters.DeletedFileIds ?? []);
        await run.LoadAsync(cancellationToken).ConfigureAwait(false);
        run.Discover(roots, cancellationToken);
        progress(0.05);
        await run.CheckMassLossAsync(cancellationToken).ConfigureAwait(false);
        var summary = await run.ApplyAsync(cancellationToken).ConfigureAwait(false);
        await run.ReportUnavailableAsync(cancellationToken).ConfigureAwait(false);
        LogFinished(logger, library.Id, fullScan ? "full" : "partial", summary.Added, summary.Changed, summary.Missing, summary.Reappeared,
            summary.ItemsRemoved, summary.ItemsReactivated, summary.Skipped);
        return summary;
    }

    /// <summary>Zustand eines Laufs. Alle Items, Versionen und Dateien der Bibliothek werden einmal geladen und im Speicher abgeglichen.</summary>
    private sealed class Run(
        LibraryScanner owner,
        SnugshelfDbContext db,
        Library library,
        ILibraryTypeHandler handler,
        LibrarySettings settings,
        DateTimeOffset now,
        bool fullScan,
        Action<double> progress,
        IReadOnlyList<Guid> deletedFileIds)
    {
        private readonly Dictionary<Guid, Item> _items = [];
        private readonly Dictionary<Guid, MediaVersion> _versions = [];
        private readonly Dictionary<string, MediaFile> _filesByPath = new(StringComparer.Ordinal);
        private readonly Dictionary<Guid, List<MediaFile>> _filesOfVersion = [];
        private readonly Dictionary<Guid, ParsedMediaPath> _parsedKnown = [];
        private readonly Dictionary<(Guid ItemId, string StackKey), Guid> _stacks = [];
        private readonly Dictionary<Guid, List<string>> _externalByFile = [];
        private readonly Dictionary<string, Guid> _anchors = new(StringComparer.Ordinal);
        private readonly Dictionary<(Guid Parent, ItemKind Kind, int Index), Guid> _children = [];
        private readonly Dictionary<Guid, LibraryFolder> _folders = library.Folders.ToDictionary(f => f.Id);
        private readonly FolderListing _listing = new();
        private readonly List<ScanRoot> _scanned = [];
        private readonly List<LibraryFolder> _unavailable = [];
        private readonly List<(DiscoveredFile File, ScanRoot Root, ParsedMediaPath Parsed)> _new = [];
        private readonly List<(MediaFile File, DiscoveredFile Found)> _changed = [];
        private readonly List<(MediaFile File, DiscoveredFile Found)> _present = [];
        private readonly List<MediaFile> _missing = [];
        private readonly HashSet<Guid> _touched = [];
        private readonly HashSet<Guid> _created = [];
        private readonly HashSet<Guid> _removed = [];

        /// <summary>Every item reported in <see cref="ItemsScanned"/> during this run: its refresh applies the theme anyway.</summary>
        private readonly HashSet<Guid> _reported = [];

        /// <summary>Von den Lösch-Regeln selbst gelöschte Dateien (D106 (6)): fehlend sofort entfernt, nicht im Massenverlust.</summary>
        private readonly HashSet<Guid> _selfDeleted = [.. deletedFileIds];

        /// <summary>Aus dem Papierkorb zurückgeholte Dateien (D106 (7)): ihre Rückkehr hebt <c>RemovedAt</c> ohne <c>ReactivatedAt</c> auf.</summary>
        private readonly HashSet<Guid> _restoredIds = [];
        private readonly HashSet<string> _restoredPaths = new(StringComparer.Ordinal);
        private int _reappeared;
        private int _skipped;
        private int _parseErrors;
        private int _presentBefore;
        private IReadOnlyDictionary<string, ManagerDate>? _managerDates;

        public async Task LoadAsync(CancellationToken cancellationToken)
        {
            var libraryId = library.Id;
            foreach (var item in await db.Items.Where(i => i.LibraryId == libraryId).ToListAsync(cancellationToken).ConfigureAwait(false))
                _items[item.Id] = item;
            var versions = await db.MediaVersions.Where(v => db.Items.Any(i => i.Id == v.ItemId && i.LibraryId == libraryId))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var version in versions)
                _versions[version.Id] = version;
            var files = await db.MediaFiles
                .Where(f => db.MediaVersions.Any(v => v.Id == f.MediaVersionId && db.Items.Any(i => i.Id == v.ItemId && i.LibraryId == libraryId)))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var file in files)
            {
                _filesByPath[file.Path] = file;
                FilesOf(file.MediaVersionId).Add(file);
            }
            _presentBefore = files.Count(f => f.MissingSince is null);
            await LoadCleanupAsync(cancellationToken).ConfigureAwait(false);
            var external = await db.MediaStreams.AsNoTracking()
                .Where(s => s.ExternalPath != null && db.MediaFiles.Any(f => f.Id == s.MediaFileId
                    && db.MediaVersions.Any(v => v.Id == f.MediaVersionId && db.Items.Any(i => i.Id == v.ItemId && i.LibraryId == libraryId))))
                .Select(s => new { s.MediaFileId, s.ExternalPath, s.Codec })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var stream in external)
            {
                if (!_externalByFile.TryGetValue(stream.MediaFileId, out var paths))
                    _externalByFile[stream.MediaFileId] = paths = [];
                paths.Add(ExternalKey(stream.ExternalPath!, stream.Codec));
            }

            foreach (var item in _items.Values.OrderBy(i => i.RemovedAt is null ? 0 : 1))
            {
                if (item.ParentId is { } parent && item.IndexNumber is { } index)
                    _children.TryAdd((parent, item.Kind, index), item.Id);
            }
            // Anker der obersten Items aus den bekannten Dateien (Ordner der Serie bzw. des Films), auch entfernte:
            // Eine neue Datei im Ordner eines entfernten Films reaktiviert ihn (Reaktivierung über den Pfad).
            foreach (var file in _filesByPath.Values)
            {
                if (file.LibraryFolderId is not { } folderId || !_folders.TryGetValue(folderId, out var folder)
                    || !_versions.TryGetValue(file.MediaVersionId, out var version) || !_items.TryGetValue(version.ItemId, out var leaf))
                    continue;
                if (TryParse(Relative(folder, file.Path), countError: false) is { } parsed)
                {
                    _anchors.TryAdd(AnchorKey(folder, parsed), Top(leaf).Id);
                    _parsedKnown[file.Id] = parsed;
                }
            }
        }

        /// <summary>
        /// Selbst gelöschte Dateien aus der DB (<see cref="ICleanupFileRemovals.ListAsync"/>, die letzten <c>MissingGraceDays</c>
        /// Tage), damit auch ein laufender Scan und der Teil-Scan eines *arr-Webhooks sie kennen, und die in derselben Zeit
        /// aus dem Papierkorb zurückgeholten (<c>TrashEntry.RestoredAt</c>, gleiche <c>MediaFileId</c> oder <c>OriginalPath</c>).
        /// </summary>
        private async Task LoadCleanupAsync(CancellationToken cancellationToken)
        {
            var since = now - TimeSpan.FromDays(settings.MissingGraceDays);
            if (owner.Services.GetService<ICleanupFileRemovals>() is { } removals)
                _selfDeleted.UnionWith(await removals.ListAsync(db, library.Id, since, cancellationToken).ConfigureAwait(false));
            var folderIds = _folders.Keys.ToList();
            var restored = await db.TrashEntries.AsNoTracking()
                .Where(t => folderIds.Contains(t.LibraryFolderId) && t.RestoredAt != null && t.RestoredAt >= since)
                .Select(t => new { t.MediaFileId, t.OriginalPath })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var entry in restored)
            {
                if (entry.MediaFileId is { } id)
                    _restoredIds.Add(id);
                _restoredPaths.Add(entry.OriginalPath);
            }
        }

        /// <summary>
        /// The type's placement of a file; a file the type could not place is a scan error of that file only (decision 8),
        /// counted for new files.
        /// </summary>
        private ParsedMediaPath? TryParse(string relativePath, bool countError)
        {
            try
            {
                return handler.ParsePath(relativePath);
            }
            catch (LibraryPathParseException e)
            {
                if (countError)
                    _parseErrors++;
                LogParseFailed(owner.Logger, library.Id, relativePath, e.Message);
                return null;
            }
        }

        private bool Restored(MediaFile file) => _restoredIds.Contains(file.Id) || _restoredPaths.Contains(file.Path);

        public void Discover(IReadOnlyList<ScanRoot> roots, CancellationToken cancellationToken)
        {
            foreach (var root in roots)
            {
                try
                {
                    FileDiscovery.Walk(root.Path, _listing, cancellationToken);
                    _scanned.Add(root);
                }
                catch (DirectoryNotFoundException) when (root.IsWholeFolder)
                {
                    // Nicht eingehängt oder gelöscht: nichts als fehlend werten, Hinweis an den Admin (ARCHITECTURE §5 „Grund für die Frist“).
                    _unavailable.Add(root.Folder);
                }
                catch (DirectoryNotFoundException)
                {
                    // Teil-Scan eines Ordners, den es nicht mehr gibt (*arr hat ihn gelöscht): seine Dateien fehlen.
                    _scanned.Add(root);
                }
            }

            var found = new Dictionary<string, (DiscoveredFile File, ScanRoot Root)>(StringComparer.Ordinal);
            foreach (var file in _listing.Files)
            {
                if (_scanned.FirstOrDefault(r => ScanScope.Contains(r.Path, file.Path)) is { } root)
                    found[file.Path] = (file, root);
            }

            foreach (var (path, (file, root)) in found)
            {
                if (_filesByPath.TryGetValue(path, out var known))
                {
                    if (known.MissingSince is not null || known.LibraryFolderId != root.Folder.Id)
                    {
                        _reappeared += known.MissingSince is not null ? 1 : 0;
                        known.MissingSince = null;
                        known.LibraryFolderId = root.Folder.Id;
                        Touch(known);
                    }
                    if (known.Size != file.Size || known.MTime != SnugshelfDbContext.TruncateToMicroseconds(file.MTime))
                        _changed.Add((known, file));
                    else
                        _present.Add((known, file));
                    continue;
                }
                // Was der Handler nicht einordnet (Untertitel, NFO, Bilder, Extras), ist keine Mediendatei.
                if (!ExternalSubtitles.IsSubtitle(path) && TryParse(Relative(root.Folder, path), countError: true) is { } parsed)
                    _new.Add((file, root, parsed));
            }

            foreach (var known in _filesByPath.Values)
            {
                if (known.MissingSince is not null || found.ContainsKey(known.Path) || known.LibraryFolderId is null)
                    continue;
                if (!_scanned.Any(r => ScanScope.Contains(r.Path, known.Path)) || _listing.Unreadable.Any(u => ScanScope.Contains(u, known.Path)))
                    continue;
                _missing.Add(known);
            }
            _new.Sort((a, b) => string.CompareOrdinal(a.File.Path, b.File.Path));
        }

        /// <summary>
        /// Massenverlust-Schutz (ARCHITECTURE §5): fehlen mehr als <c>MassLossPercent</c> % und mehr als <c>MassLossFiles</c>
        /// Dateien, endet der Scan ohne jede Änderung (auch <c>InitialScanCompletedAt</c> bleibt leer) mit Admin-Hinweis.
        /// Selbst gelöschte Dateien der Lösch-Regeln zählen nicht mit (D106 (6)).
        /// </summary>
        public async Task CheckMassLossAsync(CancellationToken cancellationToken)
        {
            var present = _presentBefore;
            var missing = _missing.Count(f => !_selfDeleted.Contains(f.Id));
            if (missing <= settings.MassLossFiles || missing * 100L <= (long)settings.MassLossPercent * Math.Max(present, 1))
                return;
            var notices = owner.Services.GetRequiredService<IAdminNotices>();
            var message = string.Create(CultureInfo.InvariantCulture,
                $"Scan of library '{library.Name}' stopped: {missing} of {present} files are missing (limit {settings.MassLossPercent} % and {settings.MassLossFiles} files). Check that all folders are mounted, then scan again.");
            await notices.RaiseAsync(AdminNoticeSeverity.Warning, ScanErrors.MassLoss, "library:" + library.Id.ToString("D"), message, cancellationToken).ConfigureAwait(false);
            LogMassLoss(owner.Logger, library.Id, missing, present);
            throw new JobFailedException(ScanErrors.MassLoss, message);
        }

        public async Task<ScanSummary> ApplyAsync(CancellationToken cancellationToken)
        {
            if (LibraryContentKinds.Of(handler) is { } content && (_new.Count > 0 || fullScan) && owner.Services.GetService<IManagerDateAdded>() is { } managers)
            {
                try
                {
                    var folders = library.Folders.Select(f => f.Path).ToList();
                    _managerDates = await managers.GetByPathAsync(content, folders, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // Media managers unavailable: go on without their date added, the next full scan applies the ranking again.
                    LogManagerDatesFailed(owner.Logger, e, library.Id);
                }
            }

            var (joined, affected) = JoinParts();
            if (joined > 0)
            {
                await CommitAsync(cancellationToken).ConfigureAwait(false);
                await EndSessionsAsync(affected, cancellationToken).ConfigureAwait(false);
            }

            var work = _new.Count + _changed.Count;
            var done = 0;
            foreach (var chunk in _new.Chunk(BatchSize))
            {
                var probes = await ProbeAllAsync(chunk.Select(c => c.File.Path), cancellationToken).ConfigureAwait(false);
                var taken = await TakenElsewhereAsync(chunk.Select(c => c.File.Path).ToList(), cancellationToken).ConfigureAwait(false);
                foreach (var (file, root, parsed) in chunk)
                {
                    if (taken.Contains(file.Path))
                    {
                        LogPathTaken(owner.Logger, file.Path);
                        continue;
                    }
                    Add(file, root, parsed, probes[file.Path]);
                }
                await CommitAsync(cancellationToken).ConfigureAwait(false);
                done += chunk.Length;
                progress(0.05 + (0.9 * done / Math.Max(work, 1)));
            }

            foreach (var chunk in _changed.Chunk(BatchSize))
            {
                var probes = await ProbeAllAsync(chunk.Select(c => c.File.Path), cancellationToken).ConfigureAwait(false);
                foreach (var (file, found) in chunk)
                    await UpdateAsync(file, found, probes[file.Path], cancellationToken).ConfigureAwait(false);
                await CommitAsync(cancellationToken).ConfigureAwait(false);
                done += chunk.Length;
                progress(0.05 + (0.9 * done / Math.Max(work, 1)));
            }

            foreach (var (file, _) in _present)
            {
                await SyncSubtitlesAsync(file, null, cancellationToken).ConfigureAwait(false);
                if (fullScan)
                    ReapplyAddedAt(file);
            }
            foreach (var file in _missing)
                file.MissingSince = now;
            TouchWhollyMissing();
            var (removed, reactivated) = ApplyRemovals();
            if (fullScan)
            {
                foreach (var root in _scanned.Where(r => r.IsWholeFolder && r.Folder.InitialScanCompletedAt is null))
                {
                    if (!_listing.Unreadable.Any(u => ScanScope.Contains(root.Path, u)))
                        root.Folder.InitialScanCompletedAt = now;
                }
            }
            await CommitAsync(cancellationToken).ConfigureAwait(false);
            await PublishThemeChangesAsync(cancellationToken).ConfigureAwait(false);
            var tombstones = await ApplyTombstonesAsync(cancellationToken).ConfigureAwait(false);
            progress(1);
            return new ScanSummary(_new.Count - _skipped, _changed.Count, _missing.Count, _reappeared, removed, reactivated, _skipped)
            {
                VersionsRemoved = tombstones,
                PartsJoined = joined,
                ParseErrors = _parseErrors,
            };
        }

        /// <summary>
        /// <see cref="ThemeFilesChanged"/> for movies not refreshed by this run whose theme files of any language in their
        /// folder or collection folder appeared, changed or disappeared (D155 (c), D162, rule in <see cref="ThemeFileDetection"/>).
        /// </summary>
        private async Task PublishThemeChangesAsync(CancellationToken cancellationToken)
        {
            var versionsOf = _versions.Values.Where(v => v.RemovedAt is null).ToLookup(v => v.ItemId);
            var libraryId = library.Id;
            var movieKinds = owner.Kinds.WithContent(ContentKind.Movie);
            var localThemes = (await db.ItemThemes.AsNoTracking()
                    .Where(t => t.SourceName == ItemTheme.LocalSourceName && t.State == ThemeState.Local
                        && db.Items.Any(i => i.Id == t.ItemId && i.LibraryId == libraryId && movieKinds.Contains(i.Kind)))
                    .Select(t => new { t.ItemId, t.Language, t.Path, t.Size })
                    .ToListAsync(cancellationToken).ConfigureAwait(false))
                .ToLookup(t => t.ItemId, t => new StoredLocalTheme(t.Language, t.Path, t.Size));
            var movies = new List<MovieThemeState>();
            foreach (var item in _items.Values)
            {
                if (!movieKinds.Contains(item.Kind) || item.RemovedAt is not null || _reported.Contains(item.Id))
                    continue;
                var first = versionsOf[item.Id].SelectMany(v => _filesOfVersion.GetValueOrDefault(v.Id) ?? [])
                    .OrderBy(f => f.MissingSince is not null).ThenBy(f => f.Path, StringComparer.Ordinal).FirstOrDefault();
                if (first is null)
                    continue;
                movies.Add(new MovieThemeState(item.Id, first.Path, [.. localThemes[item.Id]]));
            }
            if (movies.Count == 0)
                return;
            var listed = _listing.Files.Where(f => ThemeFileDetection.IsThemeFile(Path.GetFileName(f.Path)))
                .ToLookup(f => Path.GetDirectoryName(f.Path) ?? string.Empty, f => new ThemeFileEntry(f.Path, f.Size), StringComparer.Ordinal);
            var roots = library.Folders.Select(f => f.Path).ToList();
            var changed = ThemeFileDetection.Changed(movies, roots, InScope, ThemesIn);
            if (changed.Count > 0)
                owner.Events.Publish(new ThemeFilesChanged(library.Id, changed));

            bool InScope(string folder) => _scanned.Any(r => ScanScope.Contains(r.Path, folder));

            IReadOnlyList<ThemeFileEntry>? ThemesIn(string folder)
            {
                if (_listing.Unreadable.Any(u => ScanScope.Contains(u, folder)))
                    return null;
                return InScope(folder) ? [.. listed[folder]] : ThemeFileDetection.ReadFolder(folder);
            }
        }

        public async Task ReportUnavailableAsync(CancellationToken cancellationToken)
        {
            if (_unavailable.Count == 0)
                return;
            var notices = owner.Services.GetRequiredService<IAdminNotices>();
            foreach (var folder in _unavailable)
            {
                LogFolderUnavailable(owner.Logger, library.Id, folder.Path);
                await notices.RaiseAsync(AdminNoticeSeverity.Warning, ScanErrors.FolderUnavailable, "library-folder:" + folder.Id.ToString("D"),
                    $"Folder '{folder.Path}' of library '{library.Name}' is missing or not mounted. Its files were not marked as missing.",
                    cancellationToken).ConfigureAwait(false);
            }
        }

        private void Add(DiscoveredFile file, ScanRoot root, ParsedMediaPath parsed, ProbeResult? probed)
        {
            var siblings = _listing.NamesIn(Path.GetDirectoryName(file.Path) ?? string.Empty);
            var addedAt = AddedAtRules.Resolve(now, ManagerDateOf(file.Path), NfoDate(file.Path, siblings),
                SnugshelfDbContext.TruncateToMicroseconds(file.MTime), root.Folder.InitialScanCompletedAt is null);

            // Hierarchie: oberstes Item über den Anker, darunter über (Eltern, Art, Nummer).
            var anchorKey = AnchorKey(root.Folder, parsed);
            Item? parent = null;
            for (var level = 0; level < parsed.Hierarchy.Count; level++)
            {
                var wanted = parsed.Hierarchy[level];
                Guid? existing = level == 0
                    ? (_anchors.TryGetValue(anchorKey, out var top) ? top : (Guid?)null)
                    : (wanted.IndexNumber is { } number && _children.TryGetValue((parent!.Id, wanted.Kind, number), out var child) ? child : null);
                if (existing is { } id && _items.TryGetValue(id, out var found))
                {
                    parent = found;
                    continue;
                }
                var item = Create(wanted, parent, addedAt);
                if (level == 0)
                    _anchors[anchorKey] = item.Id;
                else if (wanted.IndexNumber is { } index)
                    _children[(parent!.Id, wanted.Kind, index)] = item.Id;
                parent = item;
            }
            var leaf = parent!;

            // Teil einer mehrteiligen Version (D88): in die Version mit demselben Stapel-Schlüssel, solange die Nummer frei ist.
            var version = StackOf(leaf.Id, parsed);
            var joins = version is not null;
            if (version is null)
            {
                version = new MediaVersion { ItemId = leaf.Id, Name = parsed.VersionName };
                db.MediaVersions.Add(version);
                _versions[version.Id] = version;
                if (parsed.StackKey is { } stackKey)
                    _stacks[(leaf.Id, stackKey)] = version.Id;
            }
            ApplyPart(version, parsed.PartNumber, probed);
            var mediaFile = new MediaFile
            {
                MediaVersionId = version.Id,
                LibraryFolderId = root.Folder.Id,
                Path = file.Path,
                Size = file.Size,
                MTime = file.MTime,
                PartNumber = parsed.PartNumber,
                Runtime = probed?.Runtime,
            };
            AddStreams(mediaFile, probed, ExternalSubtitles.Find(file.Path, siblings));
            if (probed is not null)
            {
                mediaFile.ChaptersProbedAt = now;
                db.MediaChapters.AddRange(ChapterRows.For(mediaFile.Id, probed.Chapters));
            }
            if (joins)
                db.MediaFiles.Add(mediaFile);
            else
                version.Files.Add(mediaFile);
            FilesOf(version.Id).Add(mediaFile);
            SumRuntime(version);
            _filesByPath[mediaFile.Path] = mediaFile;
            if (leaf.Runtime is null && version.Runtime is { } runtime)
                leaf.Runtime = runtime;
            leaf.UpdatedAt = now;
            Touch(mediaFile);
        }

        private Item Create(ParsedItem parsed, Item? parent, AddedAtValue addedAt)
        {
            var title = parsed.Title.Length > Item.MaxTitleLength ? parsed.Title[..Item.MaxTitleLength] : parsed.Title;
            var item = new Item
            {
                LibraryId = library.Id,
                ParentId = parent?.Id,
                Kind = parsed.Kind,
                Title = title,
                SortTitle = title,
                Year = parsed.Year,
                IndexNumber = parsed.IndexNumber,
                ParentIndexNumber = parsed.ParentIndexNumber,
                AddedAt = addedAt.At,
                AddedAtSource = addedAt.Source,
                AddedAtProvider = addedAt.Provider,
                CreatedAt = now,
                UpdatedAt = now,
                // Neue Kinder erben die wirksame Stufe (DATA_MODEL „Altersfreigabe“), die eigene setzt erst der Match.
                EffectiveAgeRating = parent?.EffectiveAgeRating,
                ExtraJson = parsed.Extra is { Count: > 0 } extra ? JsonSerializer.Serialize(extra) : "{}",
            };
            db.Items.Add(item);
            _items[item.Id] = item;
            _touched.Add(item.Id);
            _created.Add(item.Id);
            return item;
        }

        private async Task UpdateAsync(MediaFile file, DiscoveredFile found, ProbeResult? probed, CancellationToken cancellationToken)
        {
            file.Size = found.Size;
            file.MTime = found.MTime;
            file.Runtime = probed?.Runtime;
            var version = _versions[file.MediaVersionId];
            ApplyPart(version, file.PartNumber, probed);
            SumRuntime(version);
            var old = await db.MediaStreams.Where(s => s.MediaFileId == file.Id && s.ExternalPath == null).ToListAsync(cancellationToken).ConfigureAwait(false);
            db.MediaStreams.RemoveRange(old);
            if (probed is not null)
            {
                foreach (var stream in probed.Streams)
                    db.MediaStreams.Add(Stream(file.Id, stream));
            }
            var oldChapters = await db.MediaChapters.Where(c => c.MediaFileId == file.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            db.MediaChapters.RemoveRange(oldChapters);
            if (probed is not null)
            {
                file.ChaptersProbedAt = now;
                db.MediaChapters.AddRange(ChapterRows.For(file.Id, probed.Chapters));
            }
            else
                file.ChaptersProbedAt = null;
            var siblings = _listing.NamesIn(Path.GetDirectoryName(file.Path) ?? string.Empty);
            await SyncSubtitlesAsync(file, siblings, cancellationToken).ConfigureAwait(false);
            if (_items.TryGetValue(version.ItemId, out var leaf))
                leaf.UpdatedAt = now;
            Touch(file);
        }

        /// <summary>Externe Untertitel neu abgleichen, wenn sich die Menge geändert hat (auch bei unveränderter Videodatei).</summary>
        private async Task SyncSubtitlesAsync(MediaFile file, IReadOnlyList<string>? siblings, CancellationToken cancellationToken)
        {
            siblings ??= _listing.NamesIn(Path.GetDirectoryName(file.Path) ?? string.Empty);
            var current = ExternalSubtitles.Find(file.Path, siblings);
            var known = _externalByFile.TryGetValue(file.Id, out var paths) ? paths : [];
            // Pfad und Codec: Eine .sub ohne .idx wechselt bei gleichem Pfad den Codec, wenn ihr Inhalt erkannt wird (D89).
            if (current.Select(s => ExternalKey(s.Path, s.Codec)).Order(StringComparer.Ordinal).SequenceEqual(known.Order(StringComparer.Ordinal), StringComparer.Ordinal))
                return;
            var old = await db.MediaStreams.Where(s => s.MediaFileId == file.Id && s.ExternalPath != null).ToListAsync(cancellationToken).ConfigureAwait(false);
            db.MediaStreams.RemoveRange(old);
            var index = ExternalIndexBase;
            foreach (var subtitle in current)
                db.MediaStreams.Add(External(file.Id, subtitle, index++));
            _externalByFile[file.Id] = [.. current.Select(s => ExternalKey(s.Path, s.Codec))];
            if (_versions.TryGetValue(file.MediaVersionId, out var version) && _items.TryGetValue(version.ItemId, out var leaf))
                leaf.UpdatedAt = now;
        }

        /// <summary>Externe Untertitel bekommen Indizes ab hier, damit sie nie mit Spuren im Container kollidieren.</summary>
        private const int ExternalIndexBase = 1000;

        private void AddStreams(MediaFile file, ProbeResult? probed, IReadOnlyList<ExternalSubtitle> subtitles)
        {
            if (probed is not null)
            {
                foreach (var stream in probed.Streams)
                    file.Streams.Add(Stream(file.Id, stream));
            }
            var index = ExternalIndexBase;
            foreach (var subtitle in subtitles)
                file.Streams.Add(External(file.Id, subtitle, index++));
            if (subtitles.Count > 0)
                _externalByFile[file.Id] = [.. subtitles.Select(s => ExternalKey(s.Path, s.Codec))];
        }

        /// <summary>Schlüssel einer externen Spur für den Abgleich in <see cref="SyncSubtitlesAsync"/>.</summary>
        private static string ExternalKey(string path, string? codec) => path + "\0" + codec;

        private static MediaStream Stream(Guid fileId, ProbedStream stream) => new()
        {
            MediaFileId = fileId,
            Index = stream.Index,
            Type = stream.Type,
            Codec = stream.Codec,
            Language = stream.Language,
            Title = stream.Title,
            Channels = stream.Channels,
            IsDefault = stream.IsDefault,
            IsForced = stream.IsForced,
            Profile = stream.Profile,
            Level = stream.Level,
            BitDepth = stream.BitDepth,
            Width = stream.Width,
            Height = stream.Height,
            SampleRate = stream.SampleRate,
            FrameRate = stream.FrameRate,
        };

        private static MediaStream External(Guid fileId, ExternalSubtitle subtitle, int index) => new()
        {
            MediaFileId = fileId,
            Index = index,
            Type = MediaStreamType.Subtitle,
            Codec = subtitle.Codec,
            Language = subtitle.Language,
            Title = subtitle.Title,
            IsDefault = subtitle.IsDefault,
            IsForced = subtitle.IsForced,
            ExternalPath = subtitle.Path,
            ExternalStreamIndex = subtitle.StreamIndex > 0 ? subtitle.StreamIndex : null,
        };

        private static void Apply(MediaVersion version, ProbeResult? probed)
        {
            if (probed is null)
                return;
            version.Container = probed.Container;
            version.Bitrate = probed.Bitrate;
            version.Width = probed.Width;
            version.Height = probed.Height;
            version.VideoRange = probed.VideoRange;
            version.Runtime = probed.Runtime;
        }

        /// <summary>
        /// Werte der Version aus dem Probe einer Datei (D88): Container, Auflösung und HDR von Teil 1 (bzw. der einzigen Datei),
        /// die Bitrate ist die höchste über die Teile. Die Laufzeit setzt <see cref="SumRuntime"/>.
        /// </summary>
        private void ApplyPart(MediaVersion version, int? part, ProbeResult? probed)
        {
            if (probed is null)
                return;
            var others = FilesOf(version.Id).Where(f => f.PartNumber != part).ToList();
            if (others.Count == 0 || part is not { } number || others.All(f => f.PartNumber is { } p && p > number))
            {
                var bitrate = others.Count > 0 ? version.Bitrate : null;
                Apply(version, probed);
                version.Bitrate = Max(bitrate, probed.Bitrate);
            }
            else
            {
                version.Bitrate = Max(version.Bitrate, probed.Bitrate);
            }
        }

        private static long? Max(long? a, long? b) => a is null ? b : b is null ? a : Math.Max(a.Value, b.Value);

        /// <summary>Laufzeit einer Version mit Teilen = Summe, sobald jede Datei ihre kennt (D88).</summary>
        private void SumRuntime(MediaVersion version)
        {
            var files = FilesOf(version.Id);
            if (files.Count < 2 || files.Any(f => f.Runtime is null))
                return;
            version.Runtime = TimeSpan.FromTicks(files.Sum(f => f.Runtime!.Value.Ticks));
        }

        private List<MediaFile> FilesOf(Guid versionId)
        {
            if (!_filesOfVersion.TryGetValue(versionId, out var files))
                _filesOfVersion[versionId] = files = [];
            return files;
        }

        /// <summary>Aktive Version desselben Stapels unter dem Item, in der die Teilnummer noch frei ist.</summary>
        private MediaVersion? StackOf(Guid itemId, ParsedMediaPath parsed)
        {
            if (parsed.StackKey is not { } stackKey || parsed.PartNumber is not { } part
                || !_stacks.TryGetValue((itemId, stackKey), out var versionId)
                || !_versions.TryGetValue(versionId, out var version) || version.RemovedAt is not null)
                return null;
            return FilesOf(versionId).Any(f => f.PartNumber == part) ? null : version;
        }

        /// <summary>
        /// Teile im Bestand (D88): Vor D88 bekam jede Datei eine eigene Version, „Film - cd1“ und „Film - cd2“ waren zwei.
        /// Setzt <c>PartNumber</c> und den Versionsnamen nach dem Parser, füllt <c>MediaFile.Runtime</c> aus der Version (vor
        /// D88 genau eine Datei je Version) und führt Versionen desselben Stapels zusammen: Ziel ist die mit dem kleinsten
        /// Teil, die übrigen geben ihre Dateien ab und werden Grabsteine (D75), abgeschlossene Sessions behalten so ihre
        /// Version. Eine Version, deren Nummer im Ziel schon belegt ist, bleibt eigenständig. Gibt die Zahl der Grabsteine
        /// und alle beteiligten Versionen zurück (deren offene Sessions endet <see cref="EndSessionsAsync"/>).
        /// </summary>
        private (int Joined, List<Guid> Affected) JoinParts()
        {
            var stacks = new Dictionary<(Guid ItemId, string StackKey), List<MediaVersion>>();
            foreach (var version in _versions.Values.Where(v => v.RemovedAt is null))
            {
                var files = FilesOf(version.Id);
                if (files.Count == 0)
                    continue;
                if (files.Count == 1 && files[0].Runtime is null && version.Runtime is { } runtime)
                    files[0].Runtime = runtime;
                string? stackKey = null;
                ParsedMediaPath? first = null;
                var uniform = true;
                foreach (var file in files)
                {
                    var parsed = _parsedKnown.GetValueOrDefault(file.Id);
                    if (files.Count == 1 && file.PartNumber != parsed?.PartNumber)
                        file.PartNumber = parsed?.PartNumber;
                    if (first is null)
                    {
                        first = parsed;
                        stackKey = parsed?.StackKey;
                    }
                    else if (!string.Equals(stackKey, parsed?.StackKey, StringComparison.Ordinal))
                    {
                        uniform = false;
                    }
                }
                if (!uniform || stackKey is null)
                    continue;
                if (!string.Equals(version.Name, first!.VersionName, StringComparison.Ordinal))
                    version.Name = first.VersionName;
                var key = (version.ItemId, stackKey);
                if (!stacks.TryGetValue(key, out var members))
                    stacks[key] = members = [];
                members.Add(version);
            }

            var joined = 0;
            var affected = new List<Guid>();
            foreach (var (key, members) in stacks)
            {
                var ordered = members.OrderBy(v => FilesOf(v.Id).Min(f => f.PartNumber ?? int.MaxValue)).ThenBy(v => v.Id).ToList();
                var target = ordered[0];
                _stacks[key] = target.Id;
                if (ordered.Count == 1)
                    continue;
                var taken = FilesOf(target.Id).Select(f => f.PartNumber).ToHashSet();
                foreach (var source in ordered.Skip(1))
                {
                    var moving = FilesOf(source.Id);
                    if (moving.Any(f => taken.Contains(f.PartNumber)))
                        continue;
                    foreach (var file in moving)
                    {
                        file.MediaVersionId = target.Id;
                        taken.Add(file.PartNumber);
                    }
                    FilesOf(target.Id).AddRange(moving);
                    moving.Clear();
                    target.Bitrate = Max(target.Bitrate, source.Bitrate);
                    source.RemovedAt = now;
                    affected.Add(source.Id);
                    joined++;
                }
                if (affected.Count > 0 && !affected.Contains(target.Id))
                    affected.Add(target.Id);
                SumRuntime(target);
                _touched.Add(target.ItemId);
            }
            return (joined, affected);
        }

        /// <summary>
        /// Offene Sessions auf zusammengeführten Versionen enden (Widerruf): Ihre Entscheidung und Zeitachse galten einer Datei,
        /// die jetzt ein Teil ist (D88). Nach dem Commit, damit das Register nur Beendetes verwirft.
        /// </summary>
        private async Task EndSessionsAsync(List<Guid> versionIds, CancellationToken cancellationToken)
        {
            var ended = await PlaybackSessionCleanup.CloseOpenAsync(db, db.PlaybackSessions.Where(s => versionIds.Contains(s.MediaVersionId)),
                SessionEndReason.Revoked, now, cancellationToken).ConfigureAwait(false);
            var endings = db.SessionEndings.Drain();
            if (ended > 0)
                owner.Services.GetService<ISessionRegistry>()?.ApplyEnded(endings);
        }

        /// <summary>Jeder Voll-Scan wendet die Rangfolge neu an (Review E-8): *arr verknüpft oder NFO dazugekommen.</summary>
        private void ReapplyAddedAt(MediaFile file)
        {
            if (!_versions.TryGetValue(file.MediaVersionId, out var version) || !_items.TryGetValue(version.ItemId, out var leaf))
                return;
            if (leaf.AddedAtSource is not (AddedAtSource.MTime or AddedAtSource.Scan))
                return;
            var managerDate = ManagerDateOf(file.Path);
            var siblings = _listing.NamesIn(Path.GetDirectoryName(file.Path) ?? string.Empty);
            var nfo = managerDate is null ? NfoDate(file.Path, siblings) : null;
            if (AddedAtRules.Reapply(leaf.AddedAtSource, now, managerDate, nfo) is { } better)
                (leaf.AddedAt, leaf.AddedAtSource, leaf.AddedAtProvider) = better;
        }

        /// <summary>
        /// Frist und Reaktivierung (ARCHITECTURE §5 „Fehlende Dateien“): Ein Item mit Dateien wird entfernt, wenn alle länger
        /// als <c>MissingGraceDays</c> fehlen, und reaktiviert, sobald wieder eine da ist. Eltern folgen ihren Kindern.
        /// Läuft über die ganze Bibliothek, auch beim Teil-Scan. Selbst gelöschte Dateien zählen ohne Frist (D106 (6)); kommt
        /// ein Item nur über eine Datei aus dem Papierkorb zurück, bleibt <c>ReactivatedAt</c> unverändert (D106 (7)).
        /// </summary>
        private (int Removed, int Reactivated) ApplyRemovals()
        {
            var cutoff = now - TimeSpan.FromDays(settings.MissingGraceDays);
            var filesByItem = _filesByPath.Values
                .Where(f => _versions.TryGetValue(f.MediaVersionId, out var v) && v.RemovedAt is null)
                .GroupBy(f => _versions[f.MediaVersionId].ItemId)
                .ToDictionary(g => g.Key, g => g.ToList());
            var childrenByParent = _items.Values.Where(i => i.ParentId is not null).GroupBy(i => i.ParentId!.Value).ToDictionary(g => g.Key, g => g.ToList());
            int removed = 0, reactivated = 0;
            var quiet = new HashSet<Guid>();
            foreach (var item in _items.Values.OrderByDescending(Depth))
            {
                bool remove, active, fromTrash;
                if (filesByItem.TryGetValue(item.Id, out var files))
                {
                    remove = files.All(f => f.MissingSince is { } since && (since <= cutoff || _selfDeleted.Contains(f.Id)));
                    active = files.Any(f => f.MissingSince is null);
                    fromTrash = files.Any(f => f.MissingSince is null && Restored(f));
                }
                else if (childrenByParent.TryGetValue(item.Id, out var children))
                {
                    remove = children.All(c => c.RemovedAt is not null);
                    active = children.Any(c => c.RemovedAt is null);
                    fromTrash = children.Any(c => quiet.Contains(c.Id));
                }
                else
                {
                    continue;
                }
                if (item.RemovedAt is null && remove)
                {
                    item.RemovedAt = now;
                    _removed.Add(item.Id);
                    removed++;
                }
                else if (item.RemovedAt is not null && active)
                {
                    item.RemovedAt = null;
                    if (fromTrash)
                        quiet.Add(item.Id);
                    else
                        item.ReactivatedAt = now;
                    _touched.Add(item.Id);
                    reactivated++;
                }
            }
            return (removed, reactivated);
        }

        /// <summary>
        /// Grabsteine (D75): Versionen, deren Dateien alle länger als <c>MissingGraceDays</c> fehlen, während das Item eine
        /// andere Version mit vorhandener Datei hat. Die Regel liegt nur in <see cref="MediaVersionTombstones"/>, hier nur die
        /// Auswahl der Items mit mehr als einer aktiven Version. Nach dem letzten Commit, weil die Regel per
        /// <c>ExecuteDelete</c> Dateien löscht, die der Lauf getrackt hat. Die Items melden <c>ItemsChanged</c> (Client-Event).
        /// </summary>
        private async Task<int> ApplyTombstonesAsync(CancellationToken cancellationToken)
        {
            var items = _versions.Values.Where(v => v.RemovedAt is null).GroupBy(v => v.ItemId).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            if (items.Count == 0)
                return 0;
            var result = await MediaVersionTombstones.ApplyAsync(db, items, now - TimeSpan.FromDays(settings.MissingGraceDays), now, cancellationToken,
                _selfDeleted).ConfigureAwait(false);
            if (result.ItemIds.Count > 0)
                owner.Events.Publish(new ItemsChanged(library.Id, result.ItemIds));
            return result.Versions;
        }

        /// <summary>
        /// Rückweg des Zusammenführens (D67 Punkt 1): Fehlt in diesem Lauf die letzte Datei eines obersten Items (samt
        /// Nachkommen), meldet <see cref="ItemsScanned"/> es mit, damit dessen Refresh eine Quelle mit derselben ID sucht.
        /// </summary>
        private void TouchWhollyMissing()
        {
            if (_missing.Count == 0)
                return;
            var tops = new HashSet<Guid>();
            foreach (var file in _missing)
            {
                if (_versions.TryGetValue(file.MediaVersionId, out var version) && _items.TryGetValue(version.ItemId, out var leaf))
                    tops.Add(Top(leaf).Id);
            }
            var stillPresent = _filesByPath.Values
                .Where(f => f.MissingSince is null && _versions.TryGetValue(f.MediaVersionId, out var v) && v.RemovedAt is null && _items.ContainsKey(v.ItemId))
                .Select(f => Top(_items[_versions[f.MediaVersionId].ItemId]).Id)
                .ToHashSet();
            foreach (var top in tops.Where(t => !stillPresent.Contains(t)))
                _touched.Add(top);
        }

        private int Depth(Item item)
        {
            var depth = 0;
            for (var current = item; current.ParentId is { } parent && _items.TryGetValue(parent, out var next); current = next)
                depth++;
            return depth;
        }

        private Item Top(Item item)
        {
            var current = item;
            while (current.ParentId is { } parent && _items.TryGetValue(parent, out var next))
                current = next;
            return current;
        }

        private void Touch(MediaFile file)
        {
            if (_versions.TryGetValue(file.MediaVersionId, out var version))
                _touched.Add(version.ItemId);
        }

        private ManagerDate? ManagerDateOf(string path) => _managerDates is not null && _managerDates.TryGetValue(path, out var date) ? date : null;

        private static DateTimeOffset? NfoDate(string path, IReadOnlyList<string> siblings) =>
            NfoDateAdded.Locate(path, siblings) is { } nfo ? NfoDateAdded.Read(nfo) : null;

        private async Task<Dictionary<string, ProbeResult?>> ProbeAllAsync(IEnumerable<string> paths, CancellationToken cancellationToken)
        {
            var results = new System.Collections.Concurrent.ConcurrentDictionary<string, ProbeResult?>(StringComparer.Ordinal);
            await Parallel.ForEachAsync(paths, new ParallelOptions { MaxDegreeOfParallelism = ProbeParallelism, CancellationToken = cancellationToken },
                async (path, ct) => results[path] = await owner.Probe.ProbeAsync(path, ct).ConfigureAwait(false)).ConfigureAwait(false);
            return new Dictionary<string, ProbeResult?>(results, StringComparer.Ordinal);
        }

        /// <summary>Pfade, die schon eine Datei einer anderen Bibliothek tragen (z. B. Ordner umgehängt): <c>MediaFile.Path</c> ist eindeutig.</summary>
        private async Task<HashSet<string>> TakenElsewhereAsync(List<string> paths, CancellationToken cancellationToken)
        {
            var taken = await db.MediaFiles.AsNoTracking().Where(f => paths.Contains(f.Path)).Select(f => f.Path)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            _skipped += taken.Count;
            return new HashSet<string>(taken, StringComparer.Ordinal);
        }

        private async Task CommitAsync(CancellationToken cancellationToken)
        {
            // Clip ratings and folder tags go into the same batch transaction (plan m6-clips "Scanner hook"); filler libraries only (D165).
            IReadOnlyList<Guid> clipTagsChanged = handler.Kinds.Any(d => d.Flags.HasFlag(ItemKindFlags.FillerCapable))
                ? await owner.Clips.ApplyScanAsync(db, library, ClipEntries(), cancellationToken).ConfigureAwait(false)
                : [];
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            if (_removed.Count > 0)
            {
                owner.Events.Publish(new ItemsRemoved(library.Id, [.. _removed]));
                _removed.Clear();
            }
            if (clipTagsChanged.Count > 0)
                owner.Events.Publish(new ClipTagsChanged(clipTagsChanged));
            if (_created.Count > 0)
            {
                owner.Events.Publish(new ItemsCreated(library.Id, [.. _created]));
                _created.Clear();
            }
            if (_touched.Count == 0)
                return;
            owner.Events.Publish(new ItemsScanned(library.Id, [.. _touched]));
            _reported.UnionWith(_touched);
            _touched.Clear();

            List<ClipScanEntry> ClipEntries()
            {
                var versionsOf = _versions.Values.ToLookup(v => v.ItemId);
                var entries = new List<ClipScanEntry>();
                foreach (var id in _touched)
                {
                    if (!_items.TryGetValue(id, out var item) || !owner.Kinds.Has(item.Kind, ItemKindFlags.FillerCapable))
                        continue;
                    var files = new List<ClipFile>();
                    foreach (var version in versionsOf[id])
                    {
                        foreach (var file in _filesOfVersion.GetValueOrDefault(version.Id) ?? [])
                        {
                            if (file.LibraryFolderId is { } folderId && _folders.TryGetValue(folderId, out var folder))
                                files.Add(new ClipFile(file.Path, folder.Path, file.MissingSince));
                        }
                    }
                    entries.Add(new ClipScanEntry(item, ClipRules.TagSourcePath(files)));
                }
                return entries;
            }
        }

        private static string Relative(LibraryFolder folder, string path) =>
            Path.GetRelativePath(folder.Path, path).Replace(Path.DirectorySeparatorChar, '/');

        private static string AnchorKey(LibraryFolder folder, ParsedMediaPath parsed) => folder.Id.ToString("N") + "\n" + parsed.AnchorKey;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Scan of library {LibraryId} ({Mode}) finished: {Added} added, {Changed} changed, {Missing} missing, {Reappeared} reappeared, {Removed} items removed, {Reactivated} items reactivated, {Skipped} skipped")]
    private static partial void LogFinished(ILogger logger, Guid libraryId, string mode, int added, int changed, int missing, int reappeared, int removed, int reactivated, int skipped);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scan of library {LibraryId}: {Path} not imported: {Reason}")]
    private static partial void LogParseFailed(ILogger logger, Guid libraryId, string path, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Scan of library {LibraryId} skipped: its type {Type} is not available at this start")]
    private static partial void LogTypeUnavailable(ILogger logger, Guid libraryId, string type);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scan of library {LibraryId} stopped by the mass-loss guard: {Missing} of {Present} files missing")]
    private static partial void LogMassLoss(ILogger logger, Guid libraryId, int missing, int present);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Folder {Path} of library {LibraryId} is missing or not mounted, skipped")]
    private static partial void LogFolderUnavailable(ILogger logger, Guid libraryId, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The date added of the media managers for library {LibraryId} is unavailable, scanning without it")]
    private static partial void LogManagerDatesFailed(ILogger logger, Exception exception, Guid libraryId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "File {Path} already belongs to another library, skipped")]
    private static partial void LogPathTaken(ILogger logger, string path);
}
