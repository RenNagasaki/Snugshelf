using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Metadata.Providers;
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

    /// <summary>The providers that failed for this item (D169 (2)); <see cref="RefreshOutcome.ProviderFailed"/> is any of them.</summary>
    public IReadOnlyList<string> FailedProviders { get; init; } = [];

    /// <summary>No registered provider of the library's list serves the item's kind and is active: the item stays unchanged (counter <c>noProvider</c>).</summary>
    public bool NoProvider { get; init; }
}

/// <summary>
/// Match and metadata of a top-level item with its seasons and episodes (ARCHITECTURE 5 steps 4, 5; D169 (4)). The
/// library's effective provider list runs in order: each registered provider that is active and serves the item's kind
/// adds what is still empty (<see cref="MetadataRecord.FillFrom"/>), external ids only for new keys; locked fields stay,
/// with locked external ids (fix-match) nothing is matched again. Providers that read files (NFO) are read first, their
/// ids and the path tags are safe ids (D67). Network provider calls run only in the prefetch through
/// <see cref="RemoteCalls"/> (D169 (14)); a failed provider keeps the stored values (<see cref="RefreshOutcome.ProviderFailed"/>).
/// Seasons and episodes come from the provider of the effective episode ordering and from the file providers. Age rating:
/// <c>AgeRating</c> from <c>ContentRating</c> through <see cref="AgeRatingTables"/>, <c>EffectiveAgeRating</c> down the series.
/// Merging on match (D67) in <c>MetadataRefresher.Reactivation.cs</c>, versions (D75) in <c>MetadataRefresher.Versions.cs</c>.
/// </summary>
public sealed partial class MetadataRefresher(
    IMetadataProviderRegistry registry,
    IMetadataProviders providers,
    IProviderSnapshots snapshots,
    ProviderImageSources imageSources,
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
        var noProvider = false;
        switch (run.RouteOf(item.Kind))
        {
            case Route.Clip:
                RefreshClip(run, item);
                break;
            case Route.NoProvider:
                noProvider = true;
                break;
            default:
                if (kinds.Is(item.Kind, ItemKindRole.Series))
                    await RefreshShowAsync(run, item, cancellationToken).ConfigureAwait(false);
                else
                    await RefreshMovieAsync(run, item, cancellationToken).ConfigureAwait(false);
                break;
        }
        return new RefreshOutcome(run.Changed, run.ProviderFailed, run.Obsolete, run.VisibilityChanged, run.UnmappedRatings)
        {
            FailedProviders = [.. run.Failed],
            NoProvider = noProvider,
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
        if (kinds.Describe(item.Kind) is null)
            return;
        var run = await NewRunAsync(db, library, request, remote, prefetch: true, cancellationToken).ConfigureAwait(false);
        if (run.RouteOf(item.Kind) != Route.Providers)
            return;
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
        // Theme sources and active providers are asked once in the prefetch and replayed in the transaction, so both passes use the same.
        var sources = themeDownload
            ? await remote.GetAsync(RemoteCalls.CacheKey("theme-sources"), prefetch, () => themeSources.SourcesAsync(cancellationToken)).ConfigureAwait(false)
            : [];
        var snapshot = await remote.GetAsync(RemoteCalls.CacheKey("provider-snapshot"), prefetch, () => snapshots.TakeAsync(cancellationToken)).ConfigureAwait(false);
        var registered = registry.EffectiveList(library);
        var entries = registered.Where(i => snapshot.IsMetadataActive(i.Id))
            .Select(i => providers.Find(i.Id) is { } provider ? new ProviderEntry(i, CalledIn(request, provider), provider.ReadsFiles, provider.KeyOwner ?? i.Id) : null).OfType<ProviderEntry>().ToList();
        var absent = registry.AbsentReserved(library);
        return new Run(db, library, settings, LibrarySettingKeys.LanguageOf(settings, server), time.GetUtcNow(), request, remote, prefetch)
        {
            ThemeDownload = themeDownload,
            ThemeSources = sources,
            Registered = registered,
            Entries = entries,
            AbsentReserved = absent,
            FileProviderOff = absent.Any(p => p.ReadsFiles)
                || registered.Any(i => entries.All(e => e.Id != i.Id) && providers.Find(i.Id) is { ReadsFiles: true }),
            IdentityKeys = registry.IdentityKeys(library),
            DefaultOrdering = registry.DefaultOrdering(library),
            Clip = kinds.WithoutCatalogue,
        };
    }

    private static IMetadataProvider CalledIn(RefreshRequest request, IMetadataProvider provider) =>
        request.AfterTransaction is { } after && provider is IDefersFailureNotices deferring ? deferring.InTransaction(after) : provider;

    /// <summary>
    /// A registered, active provider of the library's effective list with its contract instance and its static file
    /// members (<see cref="IMetadataProvider.ReadsFiles"/>, the effective <see cref="IMetadataProvider.KeyOwner"/>).
    /// </summary>
    private sealed record ProviderEntry(MetadataProviderInfo Info, IMetadataProvider Provider, bool ReadsFiles, string KeyOwner)
    {
        public string Id => Info.Id;
    }

    private enum Route
    {
        Providers,
        Clip,
        NoProvider,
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

        public bool ProviderFailed => Failed.Count > 0;

        /// <summary>Providers that failed for the item in this run, in failure order.</summary>
        public List<string> Failed { get; } = [];

        /// <summary>The library's effective provider list (registered providers, D169 (4)), active or not.</summary>
        public IReadOnlyList<MetadataProviderInfo> Registered { get; init; } = [];

        /// <summary>The registered and active providers of <see cref="Registered"/>, in list order.</summary>
        public IReadOnlyList<ProviderEntry> Entries { get; init; } = [];

        /// <summary>Reserved providers the library lists that are not registered at this start: their ids and ordering stay in force.</summary>
        public IReadOnlyList<ReservedProvider> AbsentReserved { get; init; } = [];

        /// <summary>The library lists a provider that reads files and does not run now: ids of its files are not known as safe.</summary>
        public bool FileProviderOff { get; init; }

        /// <summary>Identity keys of the providers in <see cref="Registered"/> and <see cref="AbsentReserved"/> (merge, path tags, safe ids).</summary>
        public IReadOnlyList<string> IdentityKeys { get; init; } = [];

        /// <summary>The library's ordering without a stored value (D169 (8)).</summary>
        public string DefaultOrdering { get; init; } = EpisodeOrderingRules.File;

        public Func<ItemKind, bool> Clip { get; init; } = _ => false;

        /// <summary>Settings as providers get them: a deep clone per query (D169 (14)).</summary>
        public JsonObject ProviderSettings() => settings?.DeepClone() as JsonObject ?? [];

        public void Fail(string providerId)
        {
            if (!Failed.Contains(providerId))
                Failed.Add(providerId);
        }

        /// <summary>
        /// Providers refresh a kind some registered provider of the list serves; with none of them active the item stays
        /// unchanged. A clip-like kind no provider of the list serves keeps its own refresh.
        /// </summary>
        public Route RouteOf(ItemKind kind)
        {
            if (Entries.Any(e => e.Info.Serves(kind.Value)))
                return Route.Providers;
            if (Registered.Any(i => i.Serves(kind.Value)))
                return Route.NoProvider;
            return Clip(kind) ? Route.Clip : Route.NoProvider;
        }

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
        var top = await ResolveAsync(run, item, file is null ? [] : [file], [], cancellationToken).ConfigureAwait(false);
        if (await TryMergeAsync(run, item, top.Ids, top.Wanted, top.Safe, top.Locked, cancellationToken).ConfigureAwait(false)
            || await TryMergeVersionsAsync(run, item, top.Ids, top.Wanted, top.Safe, top.Locked, cancellationToken).ConfigureAwait(false))
            return;
        var themeQuery = ThemeQueryOf(item, top.Record, top.Locked, top.Wanted);
        await ApplyAsync(run, item, top.Record, top.Ids, top.Wanted, top.Locked, parentEffective: null, cancellationToken).ConfigureAwait(false);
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

    private static async Task<IReadOnlyList<string>> MovieThemeFoldersAsync(Run run, string? firstFile, CancellationToken cancellationToken) =>
        firstFile is null ? [] : ThemeFiles.MovieFolders(firstFile, await LibraryFoldersAsync(run, cancellationToken).ConfigureAwait(false));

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
        var showFolder = ShowFolders.ShowFolder(episodeFiles.Values);

        var top = await ResolveAsync(run, show, [], showFolder is null ? [] : [showFolder], cancellationToken).ConfigureAwait(false);
        // Nach dem Zusammenführen refresht der Lauf das Ziel neu, die oben geladenen Kinder sind dann veraltet (D67 Punkt 4).
        if (await TryMergeAsync(run, show, top.Ids, top.Wanted, top.Safe, top.Locked, cancellationToken).ConfigureAwait(false)
            || await TryMergeVersionsAsync(run, show, top.Ids, top.Wanted, top.Safe, top.Locked, cancellationToken).ConfigureAwait(false))
            return;
        var themeQuery = ThemeQueryOf(show, top.Record, top.Locked, top.Wanted);
        await ApplyAsync(run, show, top.Record, top.Ids, top.Wanted, top.Locked, parentEffective: null, cancellationToken).ConfigureAwait(false);
        await ApplyThemeAsync(run, show, showFolder is null ? [] : [showFolder], themeQuery, cancellationToken).ConfigureAwait(false);

        var ordering = new Ordering(run, EpisodeOrderingRules.Effective(run.Settings, LibrarySettingKeys.Parse(show.ExtraJson), run.DefaultOrdering), top.Wanted);
        foreach (var season in seasons.Where(s => kinds.Is(s.Kind, ItemKindRole.SeriesGroup)))
        {
            var number = season.IndexNumber ?? 0;
            var children = episodes.Where(e => e.ParentId == season.Id).ToList();
            var seasonFolder = children.Select(e => episodeFiles.GetValueOrDefault(e.Id)).OfType<string>()
                .Select(Path.GetDirectoryName).OfType<string>().FirstOrDefault();
            var remoteSeason = await SeasonAsync(run, show, ordering, number, cancellationToken).ConfigureAwait(false);
            var seasonRecord = new MetadataRecord();
            foreach (var entry in run.Entries)
            {
                if (entry.ReadsFiles && entry.Info.Serves(season.Kind.Value) && showFolder is not null
                    && await FileSeasonAsync(run, entry, season, showFolder, seasonFolder, number, cancellationToken).ConfigureAwait(false) is { } local)
                    seasonRecord.FillFrom(local);
                if (entry == ordering.Entry && remoteSeason?.Season is { } seasonData)
                    seasonRecord.FillFrom(MetadataResults.ToRecord(seasonData, entry.KeyOwner));
            }
            seasonRecord.ExternalIds.Clear();
            seasonRecord.Title ??= season.Title;
            var seasonLocked = LockedFields.Read(season.LockedFields);
            var seasonIdsBefore = await IdsAsync(db, season.Id, cancellationToken).ConfigureAwait(false);
            await ApplyAsync(run, season, seasonRecord, seasonIdsBefore, seasonIdsBefore, seasonLocked, show.EffectiveAgeRating, cancellationToken).ConfigureAwait(false);

            foreach (var episode in children)
            {
                var path = episodeFiles.GetValueOrDefault(episode.Id);
                var remoteEpisode = (remoteSeason?.Episodes ?? []).FirstOrDefault(r => r is not null && r.SeasonNumber == number && r.EpisodeNumber == episode.IndexNumber);
                var episodeRecord = new MetadataRecord();
                var fileIds = new Dictionary<string, string>(StringComparer.Ordinal);
                var remoteIds = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var entry in run.Entries)
                {
                    if (entry.ReadsFiles && entry.Info.Serves(episode.Kind.Value) && path is not null
                        && await FileItemAsync(run, entry, episode, [path], [], cancellationToken).ConfigureAwait(false) is { } local)
                    {
                        foreach (var (provider, value) in local.ExternalIds)
                            fileIds.TryAdd(provider, value);
                        local.ExternalIds.Clear();
                        episodeRecord.FillFrom(local);
                    }
                    if (entry == ordering.Entry && remoteEpisode?.Data is { } episodeData)
                    {
                        var data = MetadataResults.ToRecord(episodeData, entry.KeyOwner);
                        foreach (var (provider, value) in data.ExternalIds)
                            remoteIds.TryAdd(provider, value);
                        data.ExternalIds.Clear();
                        episodeRecord.FillFrom(data);
                    }
                }
                var episodeLocked = LockedFields.Read(episode.LockedFields);
                var before = await IdsAsync(db, episode.Id, cancellationToken).ConfigureAwait(false);
                var episodeWanted = MergeIds(before, fileIds, episodeLocked);
                if (!episodeLocked.Contains(LockedFields.ExternalIds))
                    ordering.Apply(episodeWanted, before, remoteIds);
                await ApplyAsync(run, episode, episodeRecord, before, episodeWanted, episodeLocked, season.EffectiveAgeRating, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// The effective episode ordering of a series (D169 (8)): <see cref="Entry"/> is its provider when it is registered,
    /// active and in the list. The episode ids of every provider of the list with orderings follow the ordering (D48):
    /// none under <c>file</c>, else the ordering provider's id of the entry with the same numbers; when that provider is
    /// not active or failed, its stored episode ids stay (like a provider failure).
    /// </summary>
    private sealed class Ordering
    {
        private readonly HashSet<string> _governed;
        private string? _kept;

        public Ordering(Run run, string value, IReadOnlyDictionary<string, string> showIds)
        {
            _governed = [.. run.Registered.Where(i => i.Orderings.Count > 0).Select(i => i.Id),
                .. run.AbsentReserved.Where(p => p.DefaultOrdering is not null).Select(p => p.Id)];
            ShowIds = showIds.ToDictionary(StringComparer.Ordinal);
            if (EpisodeOrderingRules.ProviderOf(value) is not { } providerId || EpisodeOrderingRules.NameOf(value) is not { } name)
                return;
            Name = name;
            _governed.Add(providerId);
            var entry = run.Entries.FirstOrDefault(e => e.Id == providerId && e.Info.Orderings.Contains(name, StringComparer.Ordinal));
            if (entry is null || run.Failed.Contains(providerId))
            {
                _kept = providerId;
                return;
            }
            Entry = entry;
            SeriesKey = showIds.GetValueOrDefault(providerId);
        }

        public string? Name { get; }

        public ProviderEntry? Entry { get; private set; }

        public string? SeriesKey { get; }

        public Dictionary<string, string> ShowIds { get; }

        public void Failed()
        {
            _kept = Entry?.Id;
            Entry = null;
        }

        public void Apply(Dictionary<string, string> wanted, IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> remoteIds)
        {
            foreach (var provider in _governed)
                wanted.Remove(provider);
            if (Entry is { } entry && remoteIds.TryGetValue(entry.Id, out var own))
                wanted[entry.Id] = own;
            else if (_kept is { } kept && before.TryGetValue(kept, out var stored))
                wanted[kept] = stored;
            foreach (var (provider, value) in remoteIds.Where(r => !_governed.Contains(r.Key)))
                wanted.TryAdd(provider, value);
        }
    }

    /// <summary>The season of the ordering provider, memoized; a failure keeps the stored episode ids of the whole series.</summary>
    private async Task<MetadataSeason?> SeasonAsync(Run run, Item show, Ordering ordering, int number, CancellationToken cancellationToken)
    {
        if (ordering.Entry is not { } entry || ordering.SeriesKey is not { } seriesKey || ordering.Name is not { } name)
            return null;
        var language = run.Language;
        var country = run.Library.RatingCountry;
        var known = ordering.ShowIds;
        try
        {
            return await ProviderCallAsync(run, ProviderKey(entry.Id, "season", show.Kind.Value, seriesKey, known, null, null, language, name, number),
                () => entry.Provider.GetSeasonAsync(new MetadataSeasonQuery
                {
                    SeriesKey = seriesKey,
                    SeasonNumber = number,
                    Ordering = name,
                    Language = language,
                    RatingCountry = country,
                    KnownIds = known,
                    LibrarySettings = run.ProviderSettings(),
                }, cancellationToken)).ConfigureAwait(false);
        }
        catch (ProviderUnavailableException e)
        {
            run.Fail(entry.Id);
            ordering.Failed();
            LogProviderFailed(logger, e, entry.Id, show.Id);
            return null;
        }
    }

    /// <summary>File ids replace the stored ones, except after a fix-match.</summary>
    private static Dictionary<string, string> MergeIds(IReadOnlyDictionary<string, string> current, IReadOnlyDictionary<string, string> fileIds, IReadOnlySet<string> locked)
    {
        var wanted = new Dictionary<string, string>(current, StringComparer.Ordinal);
        if (locked.Contains(LockedFields.ExternalIds))
            return wanted;
        foreach (var (provider, value) in fileIds)
            wanted[provider] = value;
        return wanted;
    }

    /// <summary>The merged data and ids of a top-level item before writing (<see cref="ResolveAsync"/>).</summary>
    private sealed record Resolved(
        MetadataRecord Record, Dictionary<string, string> Ids, Dictionary<string, string> Wanted, Dictionary<string, string> Safe, IReadOnlySet<string> Locked);

    /// <summary>
    /// The provider chain of a top-level item (D169 (4)): file providers first for their ids (safe ids with the path tags,
    /// they replace stored ids), then every active provider serving the kind in list order. A provider without its own key
    /// is asked to match with the ids known so far; a non-search match through safe ids of its identity keys is safe too
    /// (D67 point 2), a search hit never. The first searching provider owns <c>Item.MatchKey</c> and the re-match (D119).
    /// </summary>
    private async Task<Resolved> ResolveAsync(Run run, Item item, IReadOnlyList<string> files, IReadOnlyList<string> folders, CancellationToken cancellationToken)
    {
        var kind = item.Kind.Value;
        var serving = run.Entries.Where(e => e.Info.Serves(kind)).ToList();
        var locked = LockedFields.Read(item.LockedFields);
        var ids = await IdsAsync(run.Db, item.Id, cancellationToken).ConfigureAwait(false);
        var fileRecords = new Dictionary<string, MetadataRecord>(StringComparer.Ordinal);
        var fileIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in serving.Where(e => e.ReadsFiles))
        {
            if (await FileItemAsync(run, entry, item, files, folders, cancellationToken).ConfigureAwait(false) is not { } local)
                continue;
            foreach (var (provider, value) in local.ExternalIds)
                fileIds.TryAdd(provider, value);
            local.ExternalIds.Clear();
            fileRecords[entry.Id] = local;
        }
        var (safe, parsed) = await SafeIdsAsync(run, item, fileIds, cancellationToken).ConfigureAwait(false);
        var wanted = MergeIds(ids, fileIds, locked);
        var record = new MetadataRecord();
        var match = serving.FirstOrDefault(e => e.Info.SupportsSearch);
        var fileTitle = fileRecords.Values.Select(r => r.Title).FirstOrDefault(t => t is not null);
        var fileYear = fileRecords.Values.Select(r => r.Year).FirstOrDefault(y => y is not null);
        foreach (var entry in serving)
        {
            if (entry.ReadsFiles)
            {
                if (fileRecords.TryGetValue(entry.Id, out var local))
                    record.FillFrom(local);
                continue;
            }
            var title = record.Title ?? fileTitle ?? parsed?.Title ?? item.Title;
            var year = record.Year ?? fileYear ?? (parsed is null ? item.Year : parsed.Year);
            try
            {
                if (await ProviderDataAsync(run, item, entry, entry == match, title, year, wanted, fileIds, locked, safe, cancellationToken).ConfigureAwait(false) is { } data)
                    record.FillFrom(data);
            }
            catch (ProviderUnavailableException e)
            {
                run.Fail(entry.Id);
                LogProviderFailed(logger, e, entry.Id, item.Id);
            }
        }
        return new Resolved(record, ids, wanted, safe, locked);
    }

    private async Task<MetadataRecord?> ProviderDataAsync(
        Run run, Item item, ProviderEntry entry, bool matchProvider, string title, int? year, Dictionary<string, string> wanted,
        IReadOnlyDictionary<string, string> fileIds, IReadOnlySet<string> locked, Dictionary<string, string> safe, CancellationToken cancellationToken)
    {
        var id = entry.Id;
        var term = MatchKeyOf(title, year);
        if (matchProvider && Rematch(run, item, id, wanted, locked, safe, term))
        {
            // Without a hit the old match stays, else the new one replaces every id that does not come from the files.
            if (await MatchAsync(run, item, entry, title, year, new Dictionary<string, string>(), cancellationToken).ConfigureAwait(false) is { } again
                && again.Key != wanted[id])
            {
                wanted.Clear();
                foreach (var (provider, value) in fileIds)
                    wanted[provider] = value;
                wanted[id] = again.Key;
            }
            SetMatchKey(run, item, term);
        }
        if (!wanted.ContainsKey(id) && !locked.Contains(LockedFields.ExternalIds))
        {
            var known = wanted.ToDictionary(StringComparer.Ordinal);
            if (await MatchAsync(run, item, entry, title, year, known, cancellationToken).ConfigureAwait(false) is { } found)
            {
                wanted[id] = found.Key;
                if (found.BySearch)
                {
                    if (matchProvider)
                        SetMatchKey(run, item, term);
                }
                else if (entry.Info.IdentityKeys.Contains(id, StringComparer.Ordinal))
                {
                    var through = known.Where(k => k.Key != id && entry.Info.IdentityKeys.Contains(k.Key, StringComparer.Ordinal)).ToList();
                    if (through.Count > 0 && through.All(k => safe.GetValueOrDefault(k.Key) == k.Value))
                        safe.TryAdd(id, found.Key);
                }
            }
        }
        var own = wanted.GetValueOrDefault(id);
        var knownIds = wanted.ToDictionary(StringComparer.Ordinal);
        var (language, country) = (run.Language, run.Library.RatingCountry);
        var result = await ProviderCallAsync(run, ProviderKey(id, "get", item.Kind.Value, own, knownIds, title, year, language, null, null),
            () => entry.Provider.GetAsync(new MetadataQuery
            {
                Kind = item.Kind.Value,
                Title = title,
                Year = year,
                Language = language,
                RatingCountry = country,
                KnownIds = knownIds,
                OwnKey = own,
                LibrarySettings = run.ProviderSettings(),
            }, cancellationToken)).ConfigureAwait(false);
        if (result is null)
            return null;
        var data = MetadataResults.ToRecord(result, entry.KeyOwner);
        foreach (var (provider, value) in data.ExternalIds)
            wanted.TryAdd(provider, value);
        data.ExternalIds.Clear();
        return data;
    }

    private async Task<MetadataMatch?> MatchAsync(
        Run run, Item item, ProviderEntry entry, string title, int? year, Dictionary<string, string> known, CancellationToken cancellationToken)
    {
        var (language, country) = (run.Language, run.Library.RatingCountry);
        var match = await ProviderCallAsync(run, ProviderKey(entry.Id, "match", item.Kind.Value, null, known, title, year, language, null, null),
            () => entry.Provider.MatchAsync(new MetadataQuery
            {
                Kind = item.Kind.Value,
                Title = title,
                Year = year,
                Language = language,
                RatingCountry = country,
                KnownIds = known,
                LibrarySettings = run.ProviderSettings(),
            }, cancellationToken)).ConfigureAwait(false);
        return match is not null && ProviderRules.IsValidExternalId(match.Key) && match.Key.Length <= ExternalId.MaxValueLength ? match : null;
    }

    /// <summary>
    /// A file provider's data of an item; local reads run in both passes, outside the network memo. A failure is that
    /// provider's failure for the item (<c>null</c>, stored values stay).
    /// </summary>
    private Task<MetadataRecord?> FileItemAsync(
        Run run, ProviderEntry entry, Item item, IReadOnlyList<string> files, IReadOnlyList<string> folders, CancellationToken cancellationToken) =>
        FileCallAsync(run, entry, item.Id, () => entry.Provider.GetAsync(new MetadataQuery
        {
            Kind = item.Kind.Value,
            Title = item.Title,
            Year = item.Year,
            Language = run.Language,
            RatingCountry = run.Library.RatingCountry,
            Files = files,
            Folders = folders,
            LibrarySettings = run.ProviderSettings(),
        }, cancellationToken));

    private Task<MetadataRecord?> FileSeasonAsync(
        Run run, ProviderEntry entry, Item season, string showFolder, string? seasonFolder, int number, CancellationToken cancellationToken) =>
        FileCallAsync(run, entry, season.Id, () => entry.Provider.GetSeasonFromFilesAsync(new MetadataQuery
        {
            Kind = season.Kind.Value,
            Title = season.Title,
            Language = run.Language,
            RatingCountry = run.Library.RatingCountry,
            Folders = seasonFolder is null ? [showFolder] : [showFolder, seasonFolder],
            LibrarySettings = run.ProviderSettings(),
        }, number, cancellationToken));

    private async Task<MetadataRecord?> FileCallAsync(Run run, ProviderEntry entry, Guid itemId, Func<Task<MetadataResult?>> call)
    {
        try
        {
            var result = await call().ConfigureAwait(false);
            return result is null ? null : MetadataResults.ToRecord(result, entry.KeyOwner);
        }
        catch (ProviderUnavailableException e)
        {
            run.Fail(entry.Id);
            LogProviderFailed(logger, e, entry.Id, itemId);
            return null;
        }
    }

    /// <summary>
    /// Re-match (D119): the match provider's id comes from a search (no safe identity id, no fix-match) with another term
    /// than today, or the term is unknown (a match before D119, once). While a file provider is off an unknown term keeps
    /// the id: it can come from a file nobody reads now.
    /// </summary>
    private static bool Rematch(Run run, Item item, string providerId, Dictionary<string, string> wanted, IReadOnlySet<string> locked,
        Dictionary<string, string> safe, string term) =>
        wanted.ContainsKey(providerId) && !locked.Contains(LockedFields.ExternalIds) && !run.IdentityKeys.Any(safe.ContainsKey)
        && item.MatchKey != term && !(item.MatchKey is null && run.FileProviderOff);

    private static string MatchKeyOf(string title, int? year)
    {
        var query = title + "|" + year?.ToString(CultureInfo.InvariantCulture);
        return query.Length > Item.MaxMatchKeyLength ? query[..Item.MaxMatchKeyLength] : query;
    }

    /// <summary>The memo key of a provider call (D169 (14)).</summary>
    private static string ProviderKey(
        string providerId, string operation, string kind, string? ownKey, IReadOnlyDictionary<string, string> known, string? title, int? year,
        string language, string? ordering, int? season) =>
        RemoteCalls.CacheKey("provider", providerId, operation, kind, ownKey,
            string.Join('\u001e', known.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "=" + k.Value)),
            title, year, language, ordering, season);

    private static Task<T> ProviderCallAsync<T>(Run run, string key, Func<Task<T>> fetch) => run.Remote.GetProviderAsync(key, run.Prefetch, fetch);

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
            await MetadataLinks.SetCollectionAsync(db, item.Id, collection, record.CollectionProvider, record.CollectionKey, cancellationToken).ConfigureAwait(false);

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

    /// <summary>
    /// Per kind the first candidate that loads; the same source is not loaded again. Local paths must lie below the
    /// library's folders after resolving links, provider keys load through the provider's images in its first size and
    /// remote URLs through <see cref="SafeDownloader"/> (D169 (9)).
    /// </summary>
    private async Task ApplyImagesAsync(Run run, Item item, IReadOnlyList<ImageCandidate> candidates, CancellationToken cancellationToken)
    {
        if (candidates.Count == 0)
            return;
        var existing = await run.Db.ItemImages.Where(i => i.ItemId == item.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var folders = await LibraryFoldersAsync(run, cancellationToken).ConfigureAwait(false);
        foreach (var group in candidates.GroupBy(c => c.Kind))
        {
            var current = existing.FirstOrDefault(i => i.Kind == group.Key);
            foreach (var candidate in group)
            {
                if (Source(candidate, folders) is not { } source)
                    continue;
                var path = ImageStore.RelativePathFor(item.Id, group.Key, source.Key);
                if (current is not null && current.Path == path && images.Exists(path))
                    break;
                var (itemId, kind) = (item.Id, group.Key);
                var cacheKey = RemoteCalls.CacheKey("image", itemId, kind, source.Key);
                StoredImage? stored;
                try
                {
                    stored = source.Provider is null
                        ? await CallAsync(run, cacheKey, () => LoadAndStoreAsync(itemId, kind, source, cancellationToken)).ConfigureAwait(false)
                        : await ProviderCallAsync(run, cacheKey, () => LoadAndStoreAsync(itemId, kind, source, cancellationToken)).ConfigureAwait(false);
                }
                catch (ProviderUnavailableException e)
                {
                    LogImageSkipped(logger, source.Key, e.Message);
                    continue;
                }
                if (stored is null)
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

    /// <summary>Where an image candidate loads from and its source key (the cache file name follows it).</summary>
    private sealed record ImageSource(string Key, string? LocalPath, Uri? Url, string? Provider, string? ProviderKey, string? Size);

    private ImageSource? Source(ImageCandidate candidate, IReadOnlyList<string> folders)
    {
        if (candidate.Url is { } url)
            return new ImageSource(url.AbsoluteUri, null, url, null, null, null);
        if (candidate.LocalPath is { } path)
        {
            if (InsideFolders(path, folders) is not { } resolved)
            {
                LogImageSkipped(logger, path, "outside the library folders");
                return null;
            }
            var info = new FileInfo(resolved);
            return info.Exists ? new ImageSource($"file:{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}", resolved, null, null, null, null) : null;
        }
        if (candidate.Provider is { } provider && ProviderRules.IsValidImageKey(candidate.Key)
            && imageSources.Find(provider) is { Sizes: { Count: > 0 } sizes })
            return new ImageSource($"provider:{provider}:{sizes[0]}:{candidate.Key}", null, null, provider, candidate.Key, sizes[0]);
        return null;
    }

    /// <summary>The resolved path when <paramref name="path"/> (after following a link) lies below one of the folders, else <c>null</c>.</summary>
    internal static string? InsideFolders(string path, IReadOnlyList<string> folders)
    {
        string resolved;
        try
        {
            var full = Path.GetFullPath(path);
            resolved = new FileInfo(full).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? full;
            resolved = Path.GetFullPath(resolved);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        foreach (var folder in folders)
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
            if (resolved.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return resolved;
        }
        return null;
    }

    private static async Task<IReadOnlyList<string>> LibraryFoldersAsync(Run run, CancellationToken cancellationToken)
    {
        if (run.LibraryFolders is null)
        {
            var libraryId = run.Library.Id;
            run.LibraryFolders = await run.Db.LibraryFolders.AsNoTracking().Where(f => f.LibraryId == libraryId).Select(f => f.Path)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }
        return run.LibraryFolders;
    }

    /// <summary>
    /// Photos of the stored credits of a top-level item (D162, D169 (13)), per provider and stored photo: a file already in
    /// the cache costs no call, a missing one is fetched through the images of its provider. Seasons and episodes get none
    /// here, the photo route fetches them lazily. Through <see cref="RemoteCalls"/> as provider calls, so the
    /// transaction only reads.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, StoredImage>?> PersonPhotosAsync(
        Run run, Item item, IReadOnlyList<CreditRecord> credits, CancellationToken cancellationToken)
    {
        if (kinds.RoleOf(item.Kind) is not { } role || !role.IsTopLevel())
            return null;
        var photosOf = MetadataLinks.Stored(credits)
            .Where(c => c.Provider is not null && PersonPhotoFiles.IsProfilePath(c.Provider, c.Photo))
            .Select(c => (Provider: c.Provider!, Photo: c.Photo!)).Distinct().ToList();
        var photos = new Dictionary<string, StoredImage>(StringComparer.Ordinal);
        Dictionary<string, string>? known = null;
        foreach (var (provider, photo) in photosOf)
        {
            StoredImage? stored;
            try
            {
                stored = await ProviderCallAsync(run, RemoteCalls.CacheKey("person-photo", provider, photo), async () =>
                {
                    known ??= await KnownPhotosAsync(run.Db, credits, cancellationToken).ConfigureAwait(false);
                    return await StorePersonPhotoAsync(provider, photo, known.GetValueOrDefault(MetadataLinks.PhotoKey(provider, photo)), cancellationToken)
                        .ConfigureAwait(false);
                }).ConfigureAwait(false);
            }
            catch (ProviderUnavailableException e)
            {
                LogImageSkipped(logger, photo, e.Message);
                continue;
            }
            if (stored is not null)
                photos[MetadataLinks.PhotoKey(provider, photo)] = stored;
        }
        return photos;
    }

    /// <summary>BlurHash per photo of the credited people whose photo is already stored, so a present file is not decoded again.</summary>
    private static async Task<Dictionary<string, string>> KnownPhotosAsync(
        SnugshelfDbContext db, IReadOnlyList<CreditRecord> credits, CancellationToken cancellationToken)
    {
        var known = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in MetadataLinks.Stored(credits).Where(c => c.Provider is not null && c.PersonKey is not null).GroupBy(c => c.Provider!))
        {
            var provider = group.Key;
            var keys = group.Select(c => c.PersonKey!).Distinct(StringComparer.Ordinal).ToList();
            foreach (var chunk in keys.Chunk(MetadataRefreshJobHandler.IdChunk))
            {
                var rows = await db.People.AsNoTracking()
                    .Where(p => p.ProviderId == provider && p.ProviderKey != null && chunk.Contains(p.ProviderKey)
                        && p.ProfilePath != null && p.PhotoPath != null && p.PhotoBlurHash != null)
                    .Select(p => new { p.ProfilePath, p.PhotoPath, p.PhotoBlurHash }).ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (var row in rows.Where(r => r.PhotoPath == ImageStore.PersonPhotoPathFor(provider, r.ProfilePath!)))
                    known.TryAdd(MetadataLinks.PhotoKey(provider, row.ProfilePath!), row.PhotoBlurHash!);
            }
        }
        return known;
    }

    private async Task<StoredImage?> StorePersonPhotoAsync(string provider, string photo, string? knownBlurHash, CancellationToken cancellationToken)
    {
        if (await personPhotos.CachedAsync(provider, photo, knownBlurHash, cancellationToken).ConfigureAwait(false) is { } cached)
            return cached;
        try
        {
            return await personPhotos.DownloadAsync(provider, photo, cancellationToken).ConfigureAwait(false);
        }
        catch (DownloadRejectedException e)
        {
            LogImageSkipped(logger, photo, e.Message);
            return null;
        }
    }

    /// <summary>Ein Netzabruf über den Zwischenspeicher: im Vorlauf ausgeführt und abgelegt, in der Transaktion nur gelesen.</summary>
    private static Task<T> CallAsync<T>(Run run, string key, Func<Task<T>> fetch, Func<T, T>? copy = null) =>
        run.Remote.GetAsync(key, run.Prefetch, fetch, copy);

    private async Task<StoredImage?> LoadAndStoreAsync(Guid itemId, ImageKind kind, ImageSource source, CancellationToken cancellationToken)
    {
        var data = await LoadAsync(source, cancellationToken).ConfigureAwait(false);
        return data is null ? null : await images.StoreAsync(itemId, kind, source.Key, data, cancellationToken).ConfigureAwait(false);
    }

    private async Task<byte[]?> LoadAsync(ImageSource source, CancellationToken cancellationToken)
    {
        try
        {
            if (source.LocalPath is { } path)
            {
                var info = new FileInfo(path);
                return info.Length <= DownloadLimits.Default.MaxBytes ? await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false) : null;
            }
            if (source.Url is { } url)
                return await downloader.DownloadAsync(url, cancellationToken).ConfigureAwait(false);
            if (source.Provider is { } provider && imageSources.Find(provider) is { } providerImages)
            {
                var data = await providerImages.GetAsync(source.ProviderKey!, source.Size!, cancellationToken).ConfigureAwait(false);
                return data is null || data.LongLength > DownloadLimits.Default.MaxBytes ? null : data;
            }
            return null;
        }
        catch (Exception e) when (e is DownloadRejectedException or IOException or UnauthorizedAccessException)
        {
            LogImageSkipped(logger, source.Key, e.Message);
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Metadata provider {ProviderId} not reachable while refreshing item {ItemId}, stored data kept")]
    private static partial void LogProviderFailed(ILogger logger, Exception exception, string providerId, Guid itemId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Image {Source} skipped: {Reason}")]
    private static partial void LogImageSkipped(ILogger logger, string source, string reason);
}
