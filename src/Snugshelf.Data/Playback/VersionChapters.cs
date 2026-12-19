using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;

namespace Snugshelf.Data.Playback;

/// <summary>A chapter on the version axis: ticks from the start of the whole version (all parts in order).</summary>
public sealed record VersionChapter(long StartTicks, long EndTicks, string? Title);

/// <summary>
/// Chapters of a version on the version axis (LIVE_TV "Chapters (S4)", D88): the offset of a part is the sum of
/// <c>MediaFile.Runtime</c> of the parts with a smaller <c>PartNumber</c>. A version with a missing or incompatible part
/// (<see cref="MediaParts.Playable"/>) or a missing <c>Runtime</c> of an earlier part offers no chapters. Never reads
/// <c>db.Items</c>.
/// </summary>
public static class VersionChapters
{
    private const int ChunkSize = 500;

    /// <summary>
    /// Maps the part-local <paramref name="chapters"/> of <paramref name="version"/> (files loaded; streams too for a
    /// multi-part version, which <see cref="MediaParts"/> compares) in part order, then chapter index.
    /// </summary>
    public static IReadOnlyList<VersionChapter> Map(MediaVersion version, IEnumerable<MediaChapter> chapters)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(chapters);
        if (version.Files.Count == 0 || !MediaParts.Playable(version))
            return [];
        var byFile = chapters.GroupBy(c => c.MediaFileId).ToDictionary(g => g.Key, g => g.OrderBy(c => c.Index).ToList());
        var parts = MediaParts.Ordered(version);
        var result = new List<VersionChapter>();
        var offset = 0L;
        for (var i = 0; i < parts.Count; i++)
        {
            if (byFile.TryGetValue(parts[i].Id, out var own))
                result.AddRange(own.Select(c => new VersionChapter(offset + c.StartTicks, offset + c.EndTicks, c.Title)));
            if (i + 1 < parts.Count)
            {
                if (parts[i].Runtime is not { } runtime)
                    return [];
                offset += runtime.Ticks;
            }
        }
        return result;
    }

    /// <summary>
    /// Chapters per version, every requested id present (unknown versions map to empty). One query per entity type
    /// (files, streams of multi-part files, chapters) and chunk of 500 ids, independent of the number of versions.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<VersionChapter>>> ForVersionsAsync(SnugshelfDbContext db,
        IReadOnlyCollection<Guid> versionIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(versionIds);
        var result = new Dictionary<Guid, IReadOnlyList<VersionChapter>>();
        foreach (var chunk in versionIds.Distinct().Chunk(ChunkSize))
        {
            var files = await db.MediaFiles.AsNoTracking()
                .Where(f => chunk.Contains(f.MediaVersionId))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var streams = await db.MediaStreams.AsNoTracking()
                .Where(s => db.MediaFiles.Any(f => f.Id == s.MediaFileId && chunk.Contains(f.MediaVersionId)
                    && db.MediaFiles.Count(other => other.MediaVersionId == f.MediaVersionId) > 1))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var chapters = await db.MediaChapters.AsNoTracking()
                .Where(c => db.MediaFiles.Any(f => f.Id == c.MediaFileId && chunk.Contains(f.MediaVersionId)))
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            var streamsByFile = streams.ToLookup(s => s.MediaFileId);
            var chaptersByFile = chapters.ToLookup(c => c.MediaFileId);
            var filesByVersion = files.ToLookup(f => f.MediaVersionId);
            foreach (var id in chunk)
            {
                var version = new MediaVersion { Id = id };
                foreach (var file in filesByVersion[id])
                {
                    file.Streams.AddRange(streamsByFile[file.Id]);
                    version.Files.Add(file);
                }
                result[id] = Map(version, version.Files.SelectMany(f => chaptersByFile[f.Id]));
            }
        }
        return result;
    }

    public static async Task<IReadOnlyList<VersionChapter>> ForVersionAsync(SnugshelfDbContext db, Guid versionId, CancellationToken cancellationToken) =>
        (await ForVersionsAsync(db, [versionId], cancellationToken).ConfigureAwait(false))[versionId];
}
