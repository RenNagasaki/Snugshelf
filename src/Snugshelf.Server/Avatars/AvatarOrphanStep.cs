using Microsoft.EntityFrameworkCore;
using Snugshelf.Data;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Server.Avatars;

/// <summary>
/// <c>housekeeping</c> step <c>avatars</c> (D155): deletes files of the avatar folder older than <see cref="MinAge"/> that no
/// <c>User.AvatarFile</c>, <c>Appearance.LogoFile</c> or <c>Invitation.PresetAvatarFile</c> names, temp files of
/// interrupted uploads included. The age protects an upload between the file move and its commit; the files go in
/// <see cref="HousekeepingStepResult.AfterCommit"/>.
/// </summary>
public sealed class AvatarOrphanStep(AvatarStore store) : IHousekeepingStep
{
    public static readonly TimeSpan MinAge = TimeSpan.FromHours(1);

    public string Name => "avatars";

    public int Order => 89;

    public async Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var root = new DirectoryInfo(store.Root);
        if (!root.Exists)
            return new HousekeepingStepResult(0);
        var old = root.EnumerateFiles().Where(f => context.Now.UtcDateTime - f.LastWriteTimeUtc > MinAge).ToList();
        if (old.Count == 0)
            return new HousekeepingStepResult(0);
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        referenced.UnionWith(await db.Users.AsNoTracking().Where(u => u.AvatarFile != null).Select(u => u.AvatarFile!)
            .ToListAsync(cancellationToken).ConfigureAwait(false));
        referenced.UnionWith(await db.Appearance.AsNoTracking().Where(a => a.LogoFile != null).Select(a => a.LogoFile!)
            .ToListAsync(cancellationToken).ConfigureAwait(false));
        referenced.UnionWith(await db.Invitations.AsNoTracking().Where(i => i.PresetAvatarFile != null).Select(i => i.PresetAvatarFile!)
            .ToListAsync(cancellationToken).ConfigureAwait(false));
        var orphans = old.Where(f => !referenced.Contains(f.Name)).ToList();
        if (orphans.Count == 0)
            return new HousekeepingStepResult(0);
        return new HousekeepingStepResult(orphans.Count, AfterCommit: new AfterCommit(() => Delete(orphans)));
    }

    private static void Delete(IEnumerable<FileInfo> files)
    {
        foreach (var file in files)
        {
            try
            {
                file.Delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // In use or already gone: the next run retries.
            }
        }
    }
}
