using System.Text.Json;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;

namespace Snugshelf.Metadata.Anime;

/// <summary>The TMDB title of an AniList id; <see cref="Kind"/> <c>null</c> when the mapping file gave only a number.</summary>
public sealed record AnimeTmdbId(DiscoverKind? Kind, string TmdbId);

/// <summary>
/// The Fribb/anime-lists mapping <c>anime-list-full.json</c> (D155 (j)) under <c>{Paths:Cache}/anime</c>. Only a file that
/// parses as a JSON array with at least one TMDB mapping replaces the stored one (temp file, then a move), so a failed or
/// broken download keeps the last good file. <c>themoviedb_id</c> is <c>{ "tv": n }</c> or <c>{ "movie": [n, ...] }</c>
/// (first id); a plain number is kept without a kind. The parsed map stays in memory until the file changes.
/// </summary>
public sealed class AnimeMappingStore(SnugshelfSettings settings)
{
    public const string FileName = "anime-list-full.json";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private (DateTime WrittenAt, IReadOnlyDictionary<int, AnimeTmdbId> Map)? _loaded;

    public string Directory => Path.Combine(settings.Paths.Cache, "anime");

    public string FilePath => Path.Combine(Directory, FileName);

    /// <summary>AniList id to TMDB title; empty while no file was downloaded or the file is unreadable.</summary>
    public async Task<IReadOnlyDictionary<int, AnimeTmdbId>> MapAsync(CancellationToken cancellationToken)
    {
        var info = new FileInfo(FilePath);
        if (!info.Exists)
            return new Dictionary<int, AnimeTmdbId>();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            info.Refresh();
            if (_loaded is { } loaded && loaded.WrittenAt == info.LastWriteTimeUtc)
                return loaded.Map;
            IReadOnlyDictionary<int, AnimeTmdbId> map;
            try
            {
                var stream = File.OpenRead(FilePath);
                await using (stream.ConfigureAwait(false))
                    map = await ParseAsync(stream, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is JsonException or IOException or InvalidDataException)
            {
                map = new Dictionary<int, AnimeTmdbId>();
            }
            _loaded = (info.LastWriteTimeUtc, map);
            return map;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Stores <paramref name="content"/> as the new mapping file and returns its number of TMDB mappings.</summary>
    /// <exception cref="InvalidDataException">The content is no usable mapping; the stored file stays.</exception>
    public async Task<int> ReplaceAsync(Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        System.IO.Directory.CreateDirectory(Directory);
        var temporary = Path.Combine(Directory, $".{FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            var target = File.Create(temporary);
            await using (target.ConfigureAwait(false))
                await content.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
            int count;
            try
            {
                var check = File.OpenRead(temporary);
                await using (check.ConfigureAwait(false))
                    count = (await ParseAsync(check, cancellationToken).ConfigureAwait(false)).Count;
            }
            catch (JsonException e)
            {
                throw new InvalidDataException("The anime mapping is no valid JSON.", e);
            }
            if (count == 0)
                throw new InvalidDataException("The anime mapping holds no TMDB id.");
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                File.Move(temporary, FilePath, overwrite: true);
                _loaded = null;
            }
            finally
            {
                _gate.Release();
            }
            return count;
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    internal static async Task<IReadOnlyDictionary<int, AnimeTmdbId>> ParseAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The anime mapping is no JSON array.");
        var map = new Dictionary<int, AnimeTmdbId>();
        foreach (var entry in document.RootElement.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object
                || !entry.TryGetProperty("anilist_id", out var anilist) || anilist.ValueKind != JsonValueKind.Number || !anilist.TryGetInt32(out var anilistId)
                || !entry.TryGetProperty("themoviedb_id", out var tmdb) || TmdbOf(tmdb) is not { } id)
                continue;
            map.TryAdd(anilistId, id);
        }
        return map;
    }

    private static AnimeTmdbId? TmdbOf(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number)
            return Positive(value) is { } plain ? new AnimeTmdbId(null, plain) : null;
        if (value.ValueKind != JsonValueKind.Object)
            return null;
        if (value.TryGetProperty("tv", out var tv) && Positive(tv) is { } show)
            return new AnimeTmdbId(DiscoverKind.Show, show);
        if (value.TryGetProperty("movie", out var movie))
        {
            var first = movie.ValueKind == JsonValueKind.Array ? movie.EnumerateArray().Select(Positive).FirstOrDefault(m => m is not null) : Positive(movie);
            if (first is not null)
                return new AnimeTmdbId(DiscoverKind.Movie, first);
        }
        return null;
    }

    private static string? Positive(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) && number > 0
            ? number.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : null;
}
