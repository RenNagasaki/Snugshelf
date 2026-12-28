using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Metadata;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Themes;

namespace Snugshelf.Metadata.Refresh;

/// <summary>
/// Theme music of a movie or show (D125, D155 (c), D162): one row per source and language in <see cref="ItemTheme"/>.
/// Local files (<see cref="ThemeFiles.FindLocal(IEnumerable{string})"/>) replace the <c>local</c> rows. With
/// <c>ThemeDownload</c> every registered source is asked through the remote call cache (prefetch asks and downloads, the
/// transaction only reads): a failed source keeps its rows, a successful one replaces them; a source no longer
/// registered loses its rows (rows of the once built-in tvthemes move to its addon source), <c>ThemeDownload</c> off
/// removes every downloaded row. Candidates are kept when their language is <c>null</c>, the original language or a UI language and no local row of that language exists, at most
/// one per language and source. A file already in the cache is used without a download. A failed download stays <see cref="ThemeState.Missing"/> for its file name and is retried
/// only on an explicit refresh.
/// </summary>
public sealed partial class MetadataRefresher
{
    /// <summary>
    /// What the sources are asked for: the values <c>ApplyAsync</c> leaves on the item, computed from the record so the
    /// prefetch (which writes nothing) and the transaction build the same remote call keys.
    /// </summary>
    private ThemeSourceQuery ThemeQueryOf(Item item, MetadataRecord record, IReadOnlySet<string> locked, IReadOnlyDictionary<string, string> wanted)
    {
        var title = !locked.Contains(LockedFields.Title) && Clip(record.Title, Item.MaxTitleLength) is { } clipped ? clipped : item.Title;
        var year = !locked.Contains(LockedFields.Year) && record.Year is { } recordYear ? recordYear : item.Year;
        return new ThemeSourceQuery(
            kinds.Is(item.Kind, ItemKindRole.Series) ? ThemeContentKinds.Series : ThemeContentKinds.Movie, title, year,
            new SortedDictionary<string, string>(wanted.ToDictionary(), StringComparer.Ordinal), record.OriginalLanguage ?? item.OriginalLanguage);
    }

    /// <summary><paramref name="query"/> <c>null</c>: local rows only (re-apply after <c>ThemeFilesChanged</c>, no network).</summary>
    private async Task<bool> ApplyThemeAsync(
        Run run, Item item, IReadOnlyList<string> folders, ThemeSourceQuery? query, CancellationToken cancellationToken)
    {
        var itemId = item.Id;
        var rows = await run.Db.ItemThemes.Where(t => t.ItemId == itemId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var locals = ThemeFiles.FindLocal(folders);
        var changed = RemoveThemeRows(run, rows, r => r.SourceName == ItemTheme.LocalSourceName && !locals.Any(l => l.Language == r.Language));
        foreach (var local in locals)
            changed |= SetThemeRow(run, item, rows, ItemTheme.LocalSourceName, local.Language, ThemeState.Local, local.Path, local.Size);
        if (query is null)
            return changed;
        var registered = run.ThemeSources.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        if (registered.Contains(ItemTheme.TvThemesSourceName))
            changed |= RenameLegacyTvThemesRows(run, rows);
        changed |= RemoveThemeRows(run, rows, r => r.SourceName != ItemTheme.LocalSourceName && !registered.Contains(r.SourceName));
        if (run.ThemeSources.Count == 0)
            return changed;
        var localLanguages = locals.Select(l => l.Language).ToHashSet();
        foreach (var source in run.ThemeSources)
            changed |= await ApplyThemeSourceAsync(run, item, rows, source, query, localLanguages, cancellationToken).ConfigureAwait(false);
        return changed;
    }

    private async Task<bool> ApplyThemeSourceAsync(
        Run run, Item item, List<ItemTheme> rows, ThemeSourceEntry source, ThemeSourceQuery query, HashSet<string?> localLanguages,
        CancellationToken cancellationToken)
    {
        var key = RemoteCalls.CacheKey("theme-source", source.Name, query.ContentKind, query.Title, query.Year,
            string.Join(',', query.ExternalIds.Select(p => p.Key + "=" + p.Value)), query.OriginalLanguage);
        var candidates = await CallAsync(run, key, () => FindThemesAsync(item.Id, source, query, cancellationToken)).ConfigureAwait(false);
        if (candidates is null)
            return false;
        var kept = new List<(string? Language, ThemeSourceCandidate Candidate, string Name)>();
        foreach (var candidate in candidates)
        {
            string? language = null;
            if (candidate.Language is not null && (language = UiLanguages.ToIso6391(candidate.Language)) is null)
                continue;
            if (language is not null && language != query.OriginalLanguage && !UiLanguages.IsSupported(language))
                continue;
            if (localLanguages.Contains(language) || kept.Any(k => k.Language == language))
                continue;
            var name = ItemTheme.IsTvThemes(source.Name)
                ? ThemeFiles.DownloadNameFor(query.ExternalIds.GetValueOrDefault("tvdb"))
                : ThemeFiles.DownloadNameFor(source.Name, candidate.Url, candidate.MediaType);
            if (name is not null && ThemeFiles.MediaTypes.ContainsKey(candidate.MediaType))
                kept.Add((language, candidate, name));
        }
        var changed = RemoveThemeRows(run, rows, r => r.SourceName == source.Name && !kept.Any(k => k.Language == r.Language));
        foreach (var (language, candidate, name) in kept)
        {
            var existing = rows.FirstOrDefault(r => r.SourceName == source.Name && r.Language == language);
            if (themes.CachedSize(name) is { } cached)
            {
                changed |= SetThemeRow(run, item, rows, source.Name, language, ThemeState.Downloaded, name, cached);
                continue;
            }
            if (existing is { State: ThemeState.Missing } && existing.Path == name && !run.Request.Explicit)
                continue;
            var size = await CallAsync(run, RemoteCalls.CacheKey("theme", name),
                () => themes.DownloadAsync(candidate.Url, name, candidate.MediaType, cancellationToken)).ConfigureAwait(false);
            changed |= SetThemeRow(run, item, rows, source.Name, language, size is null ? ThemeState.Missing : ThemeState.Downloaded, name, size);
        }
        return changed;
    }

    /// <summary>The source's candidates, <c>null</c> when it failed (its rows stay).</summary>
    private async Task<IReadOnlyList<ThemeSourceCandidate>?> FindThemesAsync(
        Guid itemId, ThemeSourceEntry source, ThemeSourceQuery query, CancellationToken cancellationToken)
    {
        try
        {
            return await source.FindAsync(query, cancellationToken).ConfigureAwait(false) ?? [];
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // A theme source never fails the refresh (D162).
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogThemeSourceFailed(logger, e, source.Name, itemId);
            return null;
        }
    }

    /// <summary>
    /// Rows stored while tvthemes was built in take the name of the addon source with their state, path and time: a
    /// remembered miss asks nothing again and the theme URL stays. An old row beside a new one of its language is removed.
    /// </summary>
    private static bool RenameLegacyTvThemesRows(Run run, List<ItemTheme> rows)
    {
        var renamed = false;
        foreach (var row in rows.Where(r => r.SourceName == ItemTheme.LegacyTvThemesSourceName))
        {
            if (rows.Any(r => r.SourceName == ItemTheme.TvThemesSourceName && r.Language == row.Language))
                continue;
            // The prefetch needs the new name too; its context is discarded, never saved.
            row.SourceName = ItemTheme.TvThemesSourceName;
            renamed = true;
        }
        return renamed && !run.Prefetch;
    }

    private static bool RemoveThemeRows(Run run, List<ItemTheme> rows, Func<ItemTheme, bool> stale)
    {
        var removed = rows.Where(stale).ToList();
        foreach (var row in removed)
        {
            rows.Remove(row);
            if (!run.Prefetch)
                run.Db.ItemThemes.Remove(row);
        }
        return removed.Count > 0 && !run.Prefetch;
    }

    /// <summary>Adds or updates the row of (<paramref name="sourceName"/>, <paramref name="language"/>); <c>true</c> when that changed it.</summary>
    private static bool SetThemeRow(Run run, Item item, List<ItemTheme> rows, string sourceName, string? language, ThemeState state, string path, long? size)
    {
        if (run.Prefetch)
            return false;
        var row = rows.FirstOrDefault(r => r.SourceName == sourceName && r.Language == language);
        if (row is null)
        {
            row = new ItemTheme { ItemId = item.Id, Language = language, State = state, SourceName = sourceName, Path = path, Size = size, UpdatedAt = run.Now };
            rows.Add(row);
            run.Db.ItemThemes.Add(row);
            return true;
        }
        if (row.State == state && row.Path == path && row.Size == size)
            return false;
        row.State = state;
        row.Path = path;
        row.Size = size;
        row.UpdatedAt = run.Now;
        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Theme source {Source} failed for item {ItemId}, its themes are kept")]
    private static partial void LogThemeSourceFailed(ILogger logger, Exception exception, string source, Guid itemId);
}
