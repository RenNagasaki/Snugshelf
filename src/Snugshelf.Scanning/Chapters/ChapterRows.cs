using Snugshelf.Core.Entities;
using Snugshelf.Scanning.Probing;

namespace Snugshelf.Scanning.Chapters;

/// <summary>The one mapping of probed chapters to <see cref="MediaChapter"/> rows, shared by scan and backfill.</summary>
internal static class ChapterRows
{
    public static IReadOnlyList<MediaChapter> For(Guid mediaFileId, IReadOnlyList<ProbedChapter>? chapters) =>
        chapters is null
            ? []
            : chapters.Select(c => new MediaChapter
            {
                MediaFileId = mediaFileId,
                Index = c.Index,
                StartTicks = c.StartTicks,
                EndTicks = c.EndTicks,
                Title = c.Title,
            }).ToList();
}
