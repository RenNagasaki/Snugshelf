using Snugshelf.Core.Entities;
using Snugshelf.Data;

namespace Snugshelf.Scanning.Chapters;

/// <summary>
/// Files the chapter phase of <c>stream-details</c> still has to probe: present, in a library folder of a library that is
/// not being deleted, and without <see cref="MediaFile.ChaptersProbedAt"/>.
/// </summary>
public static class ChapterCandidates
{
    public static IQueryable<MediaFile> Query(SnugshelfDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.MediaFiles.Where(f => f.ChaptersProbedAt == null && f.MissingSince == null && f.LibraryFolderId != null
            && db.LibraryFolders.Any(lf => lf.Id == f.LibraryFolderId
                && db.Libraries.Any(l => l.Id == lf.LibraryId && l.DeletingAt == null)));
    }
}
