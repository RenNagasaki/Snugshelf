using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.LiveTv;
using Snugshelf.Data.Social;
using Snugshelf.Metadata.AgeRatings;
using Snugshelf.Metadata.Http;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Themes;

namespace Snugshelf.Metadata.Refresh;

/// <summary>
/// Ergebnis des Refreshs eines Items der obersten Ebene. <see cref="VisibilityChanged"/>: Items mit neuer
/// <c>EffectiveAgeRating</c> (nach dem Commit an den Sichtbarkeits-Cache). <see cref="UnmappedRatings"/>: Items mit Rohwert
/// ohne Treffer in der Tabelle. Zusammenführen (D67): <see cref="Merged"/> = gelöschte Quell-Items, <see cref="Reactivated"/> =
/// Ziel samt Nachkommen, <see cref="Notices"/> legt der Job nach dem Commit an. <see cref="LocksRequired"/>: Teilnehmer
/// brauchen Locks, die noch nicht gehalten sind, der Job rollt zurück, holt sie und wiederholt das Item.
/// </summary>
public sealed record RefreshOutcome(
    IReadOnlyList<Guid> IdentityChanged, bool ProviderFailed, IReadOnlyList<string> ObsoleteImages,
    IReadOnlyList<Guid> VisibilityChanged, int UnmappedRatings)
{
    public static RefreshOutcome Empty { get; } = new([], false, [], [], 0);

    public IReadOnlyList<Guid> Merged { get; init; } = [];

    /// <summary>Zusammengeführte Paare (D67 Punkt 7), der Job meldet sie nach dem Commit als <c>ItemsMerged</c> (M2 Welle 0b).</summary>
    public IReadOnlyList<MergedItem> MergedPairs { get; init; } = [];

    public IReadOnlyList<Guid> Reactivated { get; init; } = [];

    public IReadOnlyList<RefreshNotice> Notices { get; init; } = [];

    /// <summary>Zähler <c>reactivated</c> für <c>Job.Result</c>.</summary>
    public int ReactivatedCount { get; init; }

    /// <summary>Zähler <c>reactivate-ambiguous</c> (mehrere Kandidaten, andere ID, außerhalb des Fensters, Ablehnung).</summary>
    public int AmbiguousCount { get; init; }

    public IReadOnlyList<string> LocksRequired { get; init; } = [];

    /// <summary>Zähler <c>versions-merged</c> (D75): zwei aktive Items als ein Item mit mehreren Versionen.</summary>
    public int VersionsMergedCount { get; init; }

    /// <summary>Zähler <c>versions-ambiguous</c> (mehrere aktive Kandidaten, andere ID, Ablehnung eines Teilnehmers).</summary>
    public int VersionsAmbiguousCount { get; init; }
}

/// <summary>Liefert den TMDB-Client, wenn ein Schlüssel konfiguriert ist (<c>Metadata:TmdbApiKey</c>), sonst <c>null</c>.</summary>
public interface ITmdbClientProvider
{
    TmdbClient? Client { get; }
}

/// <summary>
/// Match und Metadaten für ein Item der obersten Ebene samt Staffeln und Episoden (ARCHITECTURE §5 Schritt 4, 5).
/// Kette: lokale Dateien (NFO, Bilder) → TMDB → NFO-URLs. Was eine frühere Quelle hat, gewinnt. Feste Felder
/// (<see cref="LockedFields"/>) bleiben, bei festen externen IDs (Fix-Match) sucht der Refresh nicht neu. Schreibt nur in
/// den Kontext des Aufrufers, gespeichert wird dort. Ist TMDB nicht erreichbar, bleiben die lokalen Daten
/// (<see cref="RefreshOutcome.ProviderFailed"/>). Altersfreigabe: <c>AgeRating</c> aus <c>ContentRating</c> über
/// <see cref="AgeRatingTables"/> (auch bei festem <c>ContentRating</c> neu bewertet), <c>EffectiveAgeRating</c> samt
/// Staffeln und Episoden einer Serie. Zusammenführen beim Match (D67) im partial <c>MetadataRefresher.Reactivation.cs</c>,
/// Versionen zusammenführen (D75) in <c>MetadataRefresher.Versions.cs</c>, beide über denselben Kern <c>MergeAsync</c>.
/// </summary>
public sealed partial class MetadataRefresher(
    ITmdbClientProvider tmdb,
    SafeDownloader downloader,
    ImageStore images,
    PersonPhotoFiles personPhotos,
    AgeRatingTables ageRatings,
    ILibraryTypeRegistry libraryTypes,
    IEnumerable<IItemMergeParticipant> participants,
    ThemeFiles themes,
    IThemeSourceProvider themeSources,
    SnugshelfSettings settings,
    IItemKinds kinds,
    TimeProvider time,
    ILogger<MetadataRefresher> logger)
{
    private static readonly string[] IdentityProviders = ["tmdb", "imdb", "tvdb"];

    // The registry is frozen after this singleton is built, so it is read on use.
    private IReadOnlyList<ILibraryTypeHandler> handlers => libraryTypes.All;

    public Task<RefreshOutcome> RefreshAsync(SnugshelfDbContext db, Library library, Item item, CancellationToken cancellationToken) =>
        RefreshAsync(db, library, item, null, null, cancellationToken);

    /// <summary>
    /// Schreibt in den Kontext des Aufrufers. Mit <paramref name="remote"/> kommen die Netzabrufe aus dessen Zwischenspeicher
    /// (vorher <see cref="PrefetchAsync"/> ohne Transaktion), ohne gehen sie direkt ans Netz.
    /// </summary>
    public async Task<RefreshOutcome> RefreshAsync(
        SnugshelfDbContext db, Library library, Item item, RefreshRequest? request, RemoteCalls? remote, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(item);
        if (kinds.Describe(item.Kind) is null)
            return RefreshOutcome.Empty;
        request ??= new RefreshRequest(Explicit: false, new HashSet<string>(StringComparer.Ordinal) { JobLockKeys.Scan(library.Id) });
        var run = await NewRunAsync(db, library, request, remote ?? new RemoteCalls { AllowLive = true }, prefetch: false, cancellationToken).ConfigureAwait(false);
        if (kinds.WithoutCatalogue(item.Kind))
            RefreshClip(run, item);
        else if (kinds.Is(item.Kind, ItemKindRole.Series))
            await RefreshShowAsync(run, item, cancellationToken).ConfigureAwait(false);
        else
            await RefreshMovieAsync(run, item, cancellationToken).ConfigureAwait(false);
        return new RefreshOutcome(run.Changed, run.ProviderFailed, run.Obsolete, run.VisibilityChanged, run.UnmappedRatings)
        {
            Merged = run.Merged,
            MergedPairs = run.MergedPairs,
            Reactivated = run.Reactivated,
            Notices = run.Notices,
            ReactivatedCount = run.ReactivatedCount,
            AmbiguousCount = run.Ambiguous,
            LocksRequired = run.LocksRequired,
            VersionsMergedCount = run.VersionsMerged,
            VersionsAmbiguousCount = run.VersionsAmbiguous,
        };
    }

    /// <summary>
    /// Vorlauf ohne Transaktion (R-H1, B1-b): derselbe Weg wie der Refresh, aber nur lesend. Führt alle Netzabrufe aus und
    /// legt die Bilder im Cache ab, Ergebnisse in <paramref name="remote"/>. Schreibt nichts in die DB und führt nicht
    /// zusammen, der Kontext wird danach verworfen.
    /// </summary>
    public async Task PrefetchAsync(SnugshelfDbContext db, Library library, Item item, RefreshRequest request, RemoteCalls remote, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(remote);
        if (kinds.Describe(item.Kind) is null || kinds.WithoutCatalogue(item.Kind))
            return;
        var run = await NewRunAsync(db, library, request, remote, prefetch: true, cancellationToken).ConfigureAwait(false);
        if (kinds.Is(item.Kind, ItemKindRole.Series))
            await RefreshShowAsync(run, item, cancellationToken).ConfigureAwait(false);
        else
            await RefreshMovieAsync(run, item, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Run> NewRunAsync(
        SnugshelfDbContext db, Library library, RefreshRequest request, RemoteCalls remote, bool prefetch, CancellationToken cancellationToken)
    {
        var settings = LibrarySettingKeys.Parse(library.Settings);
        var server = await LibrarySettingKeys.ServerLanguageAsync(db, cancellationToken).ConfigureAwait(false);
        var themeDownload = await db.ServerSettings.AsNoTracking().Where(s => s.Id == Core.Entities.ServerSettings.SingletonId).Select(s => s.ThemeDownload)
            .SingleAsync(cancellationToken).ConfigureAwait(false);
        // Asked once in the prefetch and replayed in the transaction, so both passes use the same sources.
        var sources = themeDownload
            ? await remote.GetAsync(RemoteCalls.CacheKey("theme-sources"), prefetch, () => themeSources.SourcesAsync(cancellationToken)).ConfigureAwait(false)
            : [];
        return new Run(db, library, settings, LibrarySettingKeys.LanguageOf(settings, server), time.GetUtcNow(), request, remote, prefetch)
        {
            ThemeDownload = themeDownload,
            ThemeSources = sources,
        };
    }

    private sealed class Run(
        SnugshelfDbContext db, Library library, JsonObject? settings, string language, DateTimeOffset now, RefreshRequest request, RemoteCalls remote,
        bool prefetch)
    {
        public RefreshRequest Request => request;

        public RemoteCalls Remote => remote;

        /// <summary>Vorlauf: nur lesen und Netzabrufe sammeln, nichts schreiben, nicht zusammenführen.</summary>
        public bool Prefetch => prefetch;

        /// <summary>Gesetzt, sobald zusammengeführt wurde: Der neue Refresh des Ziels führt nicht noch einmal zusammen.</summary>
        public bool Merging { get; set; }

        public List<Guid> Merged { get; } = [];

        public List<MergedItem> MergedPairs { get; } = [];

        public List<Guid> Reactivated { get; } = [];

        public List<RefreshNotice> Notices { get; } = [];

        public List<string> LocksRequired { get; } = [];

        public int ReactivatedCount { get; set; }

        public int Ambiguous { get; set; }

        public int VersionsMerged { get; set; }

        public int VersionsAmbiguous { get; set; }

        public SnugshelfDbContext Db => db;

        public Library Library => library;

        /// <summary>Sprache der Metadaten: Bibliothek vor Server vor <c>en-US</c> (D120).</summary>
        public string Language => language;

        public JsonObject? Settings => settings;

        public DateTimeOffset Now => now;

        public bool ProviderFailed { get; set; }

        public List<Guid> Changed { get; } = [];

        public List<string> Obsolete { get; } = [];

        public List<Guid> VisibilityChanged { get; } = [];

        public int UnmappedRatings { get; set; }

        public Dictionary<string, Person> People { get; } = new(StringComparer.Ordinal);

        /// <summary>Server-Einstellung <c>ThemeDownload</c> (D125), je Lauf gelesen.</summary>
        public bool ThemeDownload { get; init; }

        /// <summary>The theme sources in query order, read once per run (empty without <see cref="ThemeDownload"/>).</summary>
        public IReadOnlyList<ThemeSourceEntry> ThemeSources { get; init; } = [];

        /// <summary>Root folders of the library, read on the first movie theme lookup of the run.</summary>
        public List<string>? LibraryFolders { get; set; }
    }

    private async Task RefreshMovieAsync(Run run, Item item, CancellationToken cancellationToken)
    {
        run.Remote.Top = item.Id;
        var file = (await FirstFilesAsync(run.Db, [item.Id], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(item.Id);
        var record = file is null ? new MetadataRecord() : await LocalFiles.MovieAsync(file, cancellationToken).ConfigureAwait(false);
        var locked = LockedFields.Read(item.LockedFields);
        var ids = await IdsAsync(run.Db, item.Id, cancellationToken).ConfigureAwait(false);
        var (safe, parsed) = await SafeIdsAsync(run, item, record, cancellationToken).ConfigureAwait(false);
        var wanted = MergeIds(ids, record, locked);
        var remote = await RemoteAsync(run, isShow: false, item, record, parsed, wanted, locked, safe, cancellationToken).ConfigureAwait(false);
        if (await TryMergeAsync(run, item, ids, wanted, safe, locked, cancellationToken).ConfigureAwait(false)
            || await TryMergeVersionsAsync(run, item, ids, wanted, safe, locked, cancellationToken).ConfigureAwait(false))
            return;
        if (remote is not null)
            record.FillFrom(remote);
        var themeQuery = ThemeQueryOf(item, record, locked, wanted);
        await ApplyAsync(run, item, record, ids, wanted, locked, parentEffective: null, cancellationToken).ConfigureAwait(false);
        await ApplyThemeAsync(run, item, await MovieThemeFoldersAsync(run, file, cancellationToken).ConfigureAwait(false),
            themeQuery, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Re-applies only the local theme rows of these movies (D155 (c), D162, after <c>ThemeFilesChanged</c>, no source is
    /// asked), loaded tracked into the caller's context; at most <see cref="MetadataRefreshJobHandler.IdChunk"/> ids per call. Returns the movies whose
    /// theme changed. Other kinds and removed items are skipped: a show's theme can come from the network.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> ReapplyMovieThemesAsync(SnugshelfDbContext db, Library library, IReadOnlyCollection<Guid> movieIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(movieIds);
        var libraryId = library.Id;
        var movieKinds = kinds.TitlesOf(DiscoverKind.Movie);
        var targets = await db.Items.Where(i => movieIds.Contains(i.Id) && i.LibraryId == libraryId && movieKinds.Contains(i.Kind) && i.RemovedAt == null)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (targets.Count == 0)
            return [];
        var request = new RefreshRequest(Explicit: false, new HashSet<string>(StringComparer.Ordinal) { JobLockKeys.Scan(library.Id) });
        var run = await NewRunAsync(db, library, request, new RemoteCalls { AllowLive = true }, prefetch: false, cancellationToken).ConfigureAwait(false);
        var files = await FirstFilesAsync(db, [.. targets.Select(m => m.Id)], cancellationToken).ConfigureAwait(false);
        var changed = new List<Guid>();
        foreach (var movie in targets)
        {
            var folders = await MovieThemeFoldersAsync(run, files.GetValueOrDefault(movie.Id), cancellationToken).ConfigureAwait(false);
            if (await ApplyThemeAsync(run, movie, folders, null, cancellationToken).ConfigureAwait(false))
                changed.Add(movie.Id);
        }
        return changed;
    }

    private static async Task<IReadOnlyList<string>> MovieThemeFoldersAsync(Run run, string? firstFile, CancellationToken cancellationToken)
    {
        if (firstFile is null)
            return [];
        if (run.LibraryFolders is null)
        {
            var libraryId = run.Library.Id;
            run.LibraryFolders = await run.Db.LibraryFolders.AsNoTracking().Where(f => f.LibraryId == libraryId).Select(f => f.Path)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }
        return ThemeFiles.MovieFolders(firstFile, run.LibraryFolders);
    }

    /// <summary>
    /// A clip has no metadata source: only its age rating is re-evaluated against the library default. It never adds to
    /// <c>run.Changed</c> (identity list), a rating change reaches the cache through <c>run.VisibilityChanged</c>.
    /// </summary>
    private void RefreshClip(Run run, Item item) => ApplyAgeRating(run, item, ClipRules.DefaultAgeRating(run.Library.Settings));

    private async Task RefreshShowAsync(Run run, Item show, CancellationToken cancellationToken)
    {
        run.Remote.Top = show.Id;
        var db = run.Db;
        var seasons = await db.Items.Where(i => i.ParentId == show.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var seasonIds = seasons.Select(s => s.Id).ToList();
        var episodes = await db.Items.Where(i => i.ParentId != null && seasonIds.Contains(i.ParentId.Value)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var episodeFiles = await FirstFilesAsync(db, [.. episodes.Select(e => e.Id)], cancellationToken).ConfigureAwait(false);
        var showFolder = LocalFiles.ShowFolder(episodeFiles.Values);

        var record = showFolder is null ? new MetadataRecord() : await LocalFiles.ShowAsync(showFolder, cancellationToken).ConfigureAwait(false);
        var locked = LockedFields.Read(show.LockedFields);
        var ids = await IdsAsync(db, show.Id, cancellationToken).ConfigureAwait(false);
        var (safe, parsed) = await SafeIdsAsync(run, show, record, cancellationToken).ConfigureAwait(false);
        var wanted = MergeIds(ids, record, locked);
        var remote = await RemoteAsync(run, isShow: true, show, record, parsed, wanted, locked, safe, cancellationToken).ConfigureAwait(false);
        // Nach dem Zusammenführen refresht der Lauf das Ziel neu, die oben geladenen Kinder sind dann veraltet (D67 Punkt 4).
        if (await TryMergeAsync(run, show, ids, wanted, safe, locked, cancellationToken).ConfigureAwait(false)
            || await TryMergeVersionsAsync(run, show, ids, wanted, safe, locked, cancellationToken).ConfigureAwait(false))
            return;
        if (remote is not null)
            record.FillFrom(remote);
        var themeQuery = ThemeQueryOf(show, record, locked, wanted);
        await ApplyAsync(run, show, record, ids, wanted, locked, parentEffective: null, cancellationToken).ConfigureAwait(false);
        await ApplyThemeAsync(run, show, showFolder is null ? [] : [showFolder], themeQuery, cancellationToken).ConfigureAwait(false);

        var ordering = EpisodeOrderings.Effective(run.Settings, LibrarySettingKeys.Parse(show.ExtraJson));
        var showTmdb = wanted.GetValueOrDefault("tmdb");
        foreach (var season in seasons.Where(s => kinds.Is(s.Kind, ItemKindRole.SeriesGroup)))
        {
            var number = season.IndexNumber ?? 0;
            var children = episodes.Where(e => e.ParentId == season.Id).ToList();
            var seasonFolder = children.Select(e => episodeFiles.GetValueOrDefault(e.Id)).OfType<string>()
                .Select(Path.GetDirectoryName).OfType<string>().FirstOrDefault();
            var seasonRecord = showFolder is null ? new MetadataRecord()
                : await LocalFiles.SeasonAsync(showFolder, seasonFolder, number, cancellationToken).ConfigureAwait(false);

            IReadOnlyList<TmdbEpisode> remoteEpisodes = [];
            if (ordering == EpisodeOrderings.TmdbAired && showTmdb is not null && tmdb.Client is { } client && !run.ProviderFailed)
            {
                try
                {
                    var language = run.Language;
                    if (await CallAsync(run, RemoteCalls.CacheKey("season", showTmdb, number, language),
                            () => client.GetSeasonAsync(showTmdb, number, language, cancellationToken), CopySeason).ConfigureAwait(false) is { } remoteSeason)
                    {
                        seasonRecord.FillFrom(remoteSeason.Season);
                        remoteEpisodes = remoteSeason.Episodes;
                    }
                }
                catch (TmdbUnavailableException e)
                {
                    run.ProviderFailed = true;
                    LogProviderFailed(logger, e, show.Id);
                }
            }
            seasonRecord.Title ??= season.Title;
            var seasonLocked = LockedFields.Read(season.LockedFields);
            var seasonIdsBefore = await IdsAsync(db, season.Id, cancellationToken).ConfigureAwait(false);
            await ApplyAsync(run, season, seasonRecord, seasonIdsBefore, seasonIdsBefore, seasonLocked, show.EffectiveAgeRating, cancellationToken).ConfigureAwait(false);

            foreach (var episode in children)
            {
                var episodeRecord = episodeFiles.TryGetValue(episode.Id, out var path)
                    ? await LocalFiles.EpisodeAsync(path, cancellationToken).ConfigureAwait(false)
                    : new MetadataRecord();
                var episodeLocked = LockedFields.Read(episode.LockedFields);
                var before = await IdsAsync(db, episode.Id, cancellationToken).ConfigureAwait(false);
                var episodeWanted = MergeIds(before, episodeRecord, episodeLocked);
                if (!episodeLocked.Contains(LockedFields.ExternalIds))
                {
                    // Die Ordnung bestimmt die TMDB-Folge (D48): bei „file“ gibt es keine, bei „tmdb.aired“ die mit gleicher Nummer.
                    episodeWanted.Remove("tmdb");
                    var match = remoteEpisodes.FirstOrDefault(r => r.Season == number && r.Episode == episode.IndexNumber);
                    if (match is not null)
                    {
                        episodeRecord.FillFrom(match.Record);
                        episodeWanted["tmdb"] = match.Id;
                    }
                    else if (ordering == EpisodeOrderings.TmdbAired && run.ProviderFailed && before.TryGetValue("tmdb", out var kept))
                    {
                        episodeWanted["tmdb"] = kept;
                    }
                }
                await ApplyAsync(run, episode, episodeRecord, before, episodeWanted, episodeLocked, season.EffectiveAgeRating, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>NFO-IDs ergänzen bzw. ersetzen die vorhandenen, außer nach einem Fix-Match.</summary>
    private static Dictionary<string, string> MergeIds(IReadOnlyDictionary<string, string> current, MetadataRecord local, IReadOnlySet<string> locked)
    {
        var wanted = new Dictionary<string, string>(current, StringComparer.Ordinal);
        if (locked.Contains(LockedFields.ExternalIds))
            return wanted;
        foreach (var (provider, value) in local.ExternalIds)
            wanted[provider] = value;
        return wanted;
    }

    /// <summary>
    /// TMDB-Details, vorher die ID über IMDb/TVDB oder eine sichere Suche. Ohne Schlüssel <c>null</c>. Findet
    /// <c>FindAsync</c> die TMDB-ID über eine sichere ID, ist sie ebenfalls sicher (D67 Punkt 2), ein Suchtreffer nie.
    /// Gesucht wird mit Titel und Jahr aus NFO, sonst aus dem Pfad (<paramref name="parsed"/>), sonst vom Item.
    /// </summary>
    private async Task<MetadataRecord?> RemoteAsync(
        Run run, bool isShow, Item item, MetadataRecord local, ParsedItem? parsed, Dictionary<string, string> wanted,
        IReadOnlySet<string> locked, Dictionary<string, string> safe, CancellationToken cancellationToken)
    {
        if (tmdb.Client is not { } client)
            return null;
        var title = local.Title ?? parsed?.Title ?? item.Title;
        var year = local.Year ?? (parsed is null ? item.Year : parsed.Year);
        var language = run.Language;
        var query = MatchKeyOf(title, year);
        Task<string?> SearchAsync() => CallAsync(run, RemoteCalls.CacheKey("search", isShow, title, year, language),
            () => client.SearchAsync(isShow, title, year, language, cancellationToken));
        try
        {
            if (Rematch(item, wanted, locked, safe, query))
            {
                var again = await SearchAsync().ConfigureAwait(false);
                // Ohne Treffer bleibt der alte Match, sonst ersetzt der neue alle IDs, die nicht aus NFO oder Pfad stammen.
                if (again is not null && again != wanted["tmdb"])
                {
                    wanted.Clear();
                    foreach (var (provider, value) in local.ExternalIds)
                        wanted[provider] = value;
                    wanted["tmdb"] = again;
                }
                SetMatchKey(run, item, query);
            }
            if (!wanted.ContainsKey("tmdb") && !locked.Contains(LockedFields.ExternalIds))
            {
                string? found = null;
                foreach (var provider in new[] { "imdb", "tvdb" })
                {
                    if (found is null && wanted.TryGetValue(provider, out var value))
                    {
                        found = await CallAsync(run, RemoteCalls.CacheKey("find", isShow, provider, value),
                            () => client.FindAsync(isShow, provider, value, cancellationToken)).ConfigureAwait(false);
                        if (found is not null && safe.GetValueOrDefault(provider) == value)
                            safe.TryAdd("tmdb", found);
                    }
                }
                if (found is null)
                {
                    found = await SearchAsync().ConfigureAwait(false);
                    if (found is not null)
                        SetMatchKey(run, item, query);
                }
                if (found is not null)
                    wanted["tmdb"] = found;
            }
            if (!wanted.TryGetValue("tmdb", out var tmdbId))
                return null;
            var (detailsLanguage, country) = (run.Language, run.Library.RatingCountry);
            var remote = await CallAsync(run, RemoteCalls.CacheKey("get", isShow, tmdbId, detailsLanguage, country),
                () => client.GetAsync(isShow, tmdbId, detailsLanguage, country, cancellationToken), r => r?.Clone()).ConfigureAwait(false);
            if (remote is not null && locked.Contains(LockedFields.ExternalIds))
            {
                // Nach einem Fix-Match ergänzt TMDB nur fehlende IDs, ersetzt aber keine.
                foreach (var (provider, value) in remote.ExternalIds)
                    wanted.TryAdd(provider, value);
                remote.ExternalIds.Clear();
            }
            else if (remote is not null)
            {
                foreach (var (provider, value) in remote.ExternalIds)
                    wanted.TryAdd(provider, value);
            }
            return remote;
        }
        catch (TmdbUnavailableException e)
        {
            run.ProviderFailed = true;
            LogProviderFailed(logger, e, item.Id);
            return null;
        }
    }

    /// <summary>
    /// Neu suchen (D119): Die TMDB-ID stammt aus einer Suche (keine sichere ID, kein Fix-Match) mit einem anderen Suchbegriff
    /// als heute, oder der Suchbegriff ist unbekannt (Match vor D119, einmalig).
    /// </summary>
    private static bool Rematch(Item item, Dictionary<string, string> wanted, IReadOnlySet<string> locked, Dictionary<string, string> safe, string query) =>
        wanted.ContainsKey("tmdb") && !locked.Contains(LockedFields.ExternalIds) && !IdentityProviders.Any(safe.ContainsKey)
        && item.MatchKey != query;

    private static string MatchKeyOf(string title, int? year)
    {
        var query = title + "|" + year?.ToString(CultureInfo.InvariantCulture);
        return query.Length > Item.MaxMatchKeyLength ? query[..Item.MaxMatchKeyLength] : query;
    }

    /// <summary>Nur in der Transaktion, der Vorlauf schreibt nichts.</summary>
    private static void SetMatchKey(Run run, Item item, string query)
    {
        if (!run.Prefetch)
            item.MatchKey = query;
    }

    private async Task ApplyAsync(
        Run run, Item item, MetadataRecord record, IReadOnlyDictionary<string, string> before, Dictionary<string, string> wanted,
        IReadOnlySet<string> locked, int? parentEffective, CancellationToken cancellationToken)
    {
        if (run.Prefetch)
        {
            // Vorlauf: nur die Bilder laden und ablegen, geschrieben wird in der Transaktion.
            await ApplyImagesAsync(run, item, record.Images, cancellationToken).ConfigureAwait(false);
            if (record.Credits.Count > 0)
                await PersonPhotosAsync(run, item, record.Credits, cancellationToken).ConfigureAwait(false);
            return;
        }
        var db = run.Db;
        bool Free(string field) => !locked.Contains(field);
        if (Free(LockedFields.Title) && Clip(record.Title, Item.MaxTitleLength) is { } title)
        {
            item.Title = title;
            if (Free(LockedFields.SortTitle))
                item.SortTitle = Clip(record.SortTitle, Item.MaxTitleLength) ?? title;
        }
        else if (Free(LockedFields.SortTitle) && Clip(record.SortTitle, Item.MaxTitleLength) is { } sort)
        {
            item.SortTitle = sort;
        }
        if (Free(LockedFields.OriginalTitle) && Clip(record.OriginalTitle, Item.MaxTitleLength) is { } original)
            item.OriginalTitle = original;
        if (Free(LockedFields.Year) && record.Year is { } year)
            item.Year = year;
        if (Free(LockedFields.ReleaseDate) && record.ReleaseDate is { } release)
            item.ReleaseDate = release;
        if (Free(LockedFields.Summary) && Clip(record.Summary, 20000) is { } summary)
            item.Summary = summary;
        if (Free(LockedFields.Rating) && record.Rating is { } rating)
            item.Rating = Math.Clamp(rating, 0, 100);
        if (Free(LockedFields.ContentRating) && Clip(record.ContentRating, 64) is { } contentRating)
            item.ContentRating = contentRating;
        ApplyAgeRating(run, item, parentEffective);
        if (record.Runtime is { } runtime)
            item.Runtime = runtime;
        if (kinds.Is(item.Kind, ItemKindRole.Series) && record.SeriesStatus is { } seriesStatus)
            item.SeriesStatus = seriesStatus;
        if (record.OriginalLanguage is { } originalLanguage)
            item.OriginalLanguage = originalLanguage;
        item.UpdatedAt = run.Now;

        if (Free(LockedFields.Genres) && record.Genres.Count > 0)
            await MetadataLinks.SetGenresAsync(db, item.Id, record.Genres, cancellationToken).ConfigureAwait(false);
        if (Free(LockedFields.Tags) && record.Tags.Count > 0)
            await MetadataLinks.SetTagsAsync(db, item.Id, record.Tags, cancellationToken).ConfigureAwait(false);
        if (record.Credits.Count > 0)
        {
            var photos = await PersonPhotosAsync(run, item, record.Credits, cancellationToken).ConfigureAwait(false);
            await MetadataLinks.SetCreditsAsync(db, item.Id, record.Credits, run.People, photos, cancellationToken).ConfigureAwait(false);
        }
        if (record.CollectionName is { } collection)
            await MetadataLinks.SetCollectionAsync(db, item.Id, collection, record.CollectionTmdbId, cancellationToken).ConfigureAwait(false);

        if (await MetadataLinks.SetExternalIdsAsync(db, item.Id, before, wanted, cancellationToken).ConfigureAwait(false))
            run.Changed.Add(item.Id);
        await ApplyImagesAsync(run, item, record.Images, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Neu bewertet mit der Tabelle des Präfix-Landes bzw. der Bibliothek (D66 Punkt 11), auch ein festes
    /// <c>ContentRating</c>. Ohne neuen Rohwert (TMDB ohne Freigabe des Landes, Ausfall) bleibt der alte samt Präfix.
    /// </summary>
    private void ApplyAgeRating(Run run, Item item, int? parentEffective)
    {
        var rating = ageRatings.Evaluate(item.ContentRating, run.Library.RatingCountry);
        if (rating.Unmapped)
            run.UnmappedRatings++;
        item.AgeRating = rating.Age;
        var effective = AgeRatingInheritance.Effective(item.AgeRating, parentEffective);
        if (effective != item.EffectiveAgeRating)
        {
            item.EffectiveAgeRating = effective;
            run.VisibilityChanged.Add(item.Id);
        }
    }

    /// <summary>Je Art der erste Kandidat, der sich laden lässt. Dieselbe Quelle wird nicht neu geladen.</summary>
    private async Task ApplyImagesAsync(Run run, Item item, IReadOnlyList<ImageCandidate> candidates, CancellationToken cancellationToken)
    {
        var existing = await run.Db.ItemImages.Where(i => i.ItemId == item.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var group in candidates.GroupBy(c => c.Kind))
        {
            var current = existing.FirstOrDefault(i => i.Kind == group.Key);
            foreach (var candidate in group)
            {
                var source = SourceKey(candidate);
                if (source is null)
                    continue;
                var path = ImageStore.RelativePathFor(item.Id, group.Key, source);
                if (current is not null && current.Path == path && images.Exists(path))
                    break;
                var (itemId, kind) = (item.Id, group.Key);
                if (await CallAsync(run, RemoteCalls.CacheKey("image", itemId, kind, source),
                        () => LoadAndStoreAsync(itemId, kind, source, candidate, cancellationToken)).ConfigureAwait(false) is not { } stored)
                    continue;
                if (run.Prefetch)
                    break;
                if (current is null)
                {
                    run.Db.ItemImages.Add(new ItemImage { ItemId = item.Id, Kind = group.Key, Path = stored.Path, BlurHash = stored.BlurHash });
                }
                else
                {
                    if (current.Path != stored.Path)
                        run.Obsolete.Add(current.Path);
                    current.Path = stored.Path;
                    current.BlurHash = stored.BlurHash;
                }
                break;
            }
        }
    }

    /// <summary>
    /// Photos of the stored credits of a movie or show (D162), by profile path: a file already in the cache costs no network
    /// call, a missing one is downloaded (TMDB <see cref="PersonPhotoFiles.TmdbSize"/>). Episode guest stars and crew get
    /// none here, the photo route fetches them lazily. Through <see cref="RemoteCalls"/>, so the transaction only reads.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, StoredImage>?> PersonPhotosAsync(
        Run run, Item item, IReadOnlyList<CreditRecord> credits, CancellationToken cancellationToken)
    {
        if (kinds.DiscoverKindOf(item.Kind) is null)
            return null;
        var paths = MetadataLinks.Stored(credits).Select(c => c.ProfilePath).Where(PersonPhotoFiles.IsProfilePath).OfType<string>()
            .Distinct(StringComparer.Ordinal).ToList();
        var photos = new Dictionary<string, StoredImage>(StringComparer.Ordinal);
        Dictionary<string, string>? known = null;
        foreach (var path in paths)
        {
            var stored = await CallAsync(run, RemoteCalls.CacheKey("person-photo", path), async () =>
            {
                known ??= await KnownPhotosAsync(run.Db, credits, cancellationToken).ConfigureAwait(false);
                return await StorePersonPhotoAsync(path, known.GetValueOrDefault(path), cancellationToken).ConfigureAwait(false);
            }).ConfigureAwait(false);
            if (stored is not null)
                photos[path] = stored;
        }
        return photos;
    }

    /// <summary>BlurHash per profile path of the credited people whose photo is already stored, so a present file is not decoded again.</summary>
    private static async Task<Dictionary<string, string>> KnownPhotosAsync(
        SnugshelfDbContext db, IReadOnlyList<CreditRecord> credits, CancellationToken cancellationToken)
    {
        var tmdbIds = MetadataLinks.Stored(credits).Select(c => c.TmdbId).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var known = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var chunk in tmdbIds.Chunk(MetadataRefreshJobHandler.IdChunk))
        {
            var rows = await db.People.AsNoTracking()
                .Where(p => p.ProviderId == TransitionalCatalogue.TmdbProviderId && p.ProviderKey != null && chunk.Contains(p.ProviderKey)
                    && p.ProfilePath != null && p.PhotoPath != null && p.PhotoBlurHash != null)
                .Select(p => new { p.ProfilePath, p.PhotoPath, p.PhotoBlurHash }).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var row in rows.Where(r => r.PhotoPath == ImageStore.PersonPhotoPathFor(r.ProfilePath!)))
                known.TryAdd(row.ProfilePath!, row.PhotoBlurHash!);
        }
        return known;
    }

    private async Task<StoredImage?> StorePersonPhotoAsync(string profilePath, string? knownBlurHash, CancellationToken cancellationToken)
    {
        if (await personPhotos.CachedAsync(profilePath, knownBlurHash, cancellationToken).ConfigureAwait(false) is { } cached)
            return cached;
        try
        {
            return await personPhotos.DownloadAsync(profilePath, cancellationToken).ConfigureAwait(false);
        }
        catch (DownloadRejectedException e)
        {
            LogImageSkipped(logger, profilePath, e.Message);
            return null;
        }
    }

    private static string? SourceKey(ImageCandidate candidate)
    {
        if (candidate.Url is { } url)
            return url.AbsoluteUri;
        if (candidate.LocalPath is { } path)
        {
            var info = new FileInfo(path);
            return info.Exists ? $"file:{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}" : null;
        }
        return null;
    }

    /// <summary>Ein Netzabruf über den Zwischenspeicher: im Vorlauf ausgeführt und abgelegt, in der Transaktion nur gelesen.</summary>
    private static Task<T> CallAsync<T>(Run run, string key, Func<Task<T>> fetch, Func<T, T>? copy = null) =>
        run.Remote.GetAsync(key, run.Prefetch, fetch, copy);

    private static (MetadataRecord Season, IReadOnlyList<TmdbEpisode> Episodes)? CopySeason((MetadataRecord Season, IReadOnlyList<TmdbEpisode> Episodes)? season) =>
        season is { } s ? (s.Season.Clone(), s.Episodes.Select(e => e with { Record = e.Record.Clone() }).ToList()) : null;

    private async Task<StoredImage?> LoadAndStoreAsync(Guid itemId, ImageKind kind, string source, ImageCandidate candidate, CancellationToken cancellationToken)
    {
        var data = await LoadAsync(candidate, cancellationToken).ConfigureAwait(false);
        return data is null ? null : await images.StoreAsync(itemId, kind, source, data, cancellationToken).ConfigureAwait(false);
    }

    private async Task<byte[]?> LoadAsync(ImageCandidate candidate, CancellationToken cancellationToken)
    {
        try
        {
            if (candidate.LocalPath is { } path)
            {
                var info = new FileInfo(path);
                return info.Length <= DownloadLimits.Default.MaxBytes ? await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false) : null;
            }
            return candidate.Url is { } url ? await downloader.DownloadAsync(url, cancellationToken).ConfigureAwait(false) : null;
        }
        catch (Exception e) when (e is DownloadRejectedException or IOException or UnauthorizedAccessException)
        {
            LogImageSkipped(logger, candidate.Url?.AbsoluteUri ?? candidate.LocalPath ?? "?", e.Message);
            return null;
        }
    }

    /// <summary>
    /// Je Item die erste Datei seiner aktiven Versionen (vorhandene vor fehlenden, dann nach Pfad), eine Abfrage je
    /// <see cref="MetadataRefreshJobHandler.IdChunk"/> Items. Die Abfrage startet bei <c>MediaVersion</c> (Index
    /// <c>ItemId</c>) und geht über <c>MediaVersionId</c> zu den Dateien: Ein <c>EXISTS</c> von <c>MediaFile</c> aus
    /// prüfte unter SQLite je Aufruf alle Dateien der Datenbank, je Folge einmal unter der Schreibsperre (B1-d).
    /// </summary>
    private static async Task<Dictionary<Guid, string>> FirstFilesAsync(SnugshelfDbContext db, IReadOnlyList<Guid> itemIds, CancellationToken cancellationToken)
    {
        var first = new Dictionary<Guid, string>();
        foreach (var chunk in itemIds.Chunk(MetadataRefreshJobHandler.IdChunk))
        {
            var rows = await ActiveVersions(db, chunk).SelectMany(v => v.Files, (v, f) => new { v.ItemId, f.Path, f.MissingSince })
                .OrderBy(r => r.MissingSince != null).ThenBy(r => r.Path)
                .Select(r => new { r.ItemId, r.Path }).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var row in rows)
                first.TryAdd(row.ItemId, row.Path);
        }
        return first;
    }

    /// <summary>
    /// Aktive Versionen der genannten Items. Dateien immer von hier aus über <c>SelectMany(v =&gt; v.Files)</c> abfragen,
    /// nicht per <c>EXISTS</c> von <c>MediaFile</c> aus (siehe <see cref="FirstFilesAsync"/>).
    /// </summary>
    private static IQueryable<MediaVersion> ActiveVersions(SnugshelfDbContext db, IReadOnlyCollection<Guid> itemIds) =>
        db.MediaVersions.AsNoTracking().Where(v => itemIds.Contains(v.ItemId) && v.RemovedAt == null);

    private static async Task<Dictionary<string, string>> IdsAsync(SnugshelfDbContext db, Guid itemId, CancellationToken cancellationToken) =>
        await db.ExternalIds.AsNoTracking().Where(e => e.ItemId == itemId)
            .ToDictionaryAsync(e => e.Provider, e => e.Value, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false);

    private static string? Clip(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Length > max ? value[..max] : value;

    /// <summary>Anbieter, die eine Identität tragen (für die Liste „Ungematcht“).</summary>
    public static IReadOnlyList<string> IdentityProviderNames => IdentityProviders;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Metadata provider not reachable while refreshing item {ItemId}, local data kept")]
    private static partial void LogProviderFailed(ILogger logger, Exception exception, Guid itemId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Image {Source} skipped: {Reason}")]
    private static partial void LogImageSkipped(ILogger logger, string source, string reason);
}
