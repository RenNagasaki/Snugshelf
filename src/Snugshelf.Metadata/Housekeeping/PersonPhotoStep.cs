using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Data;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Metadata.Images;

namespace Snugshelf.Metadata.Housekeeping;

/// <summary>
/// <c>housekeeping</c> step <c>person-photos</c> (D162): deletes person photos below <c>{Paths:Cache}/images/people</c>
/// (and their sized copies) that no <c>Person.PhotoPath</c> references and that are older than <see cref="MinAge"/>, after
/// <c>metadata-orphans</c> removed orphaned people. The age spares a file a running refresh or photo request has just
/// written but not yet referenced; holds <c>scan:{lib}</c> of all libraries like <see cref="ThemeCacheStep"/>.
/// </summary>
public sealed class PersonPhotoStep(ImageStore images, IJobLock locks, HousekeepingOptions options) : IHousekeepingStep
{
    public static readonly TimeSpan MinAge = TimeSpan.FromDays(1);

    public string Name => "person-photos";

    public int Order => 91;

    public async Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var originals = new DirectoryInfo(Path.Combine(images.Root, ImageStore.PeopleFolder));
        var sizes = new DirectoryInfo(Path.Combine(images.Root, ImageStore.SizesFolder, ImageStore.PeopleFolder));
        if (!originals.Exists && !sizes.Exists)
            return new HousekeepingStepResult(0);
        await using var held = await HousekeepingLocks.AcquireAllScansAsync(db, locks, options.LockWait, cancellationToken).ConfigureAwait(false);
        var prefix = ImageStore.PeopleFolder + "/";
        var referenced = (await db.People.AsNoTracking().Where(p => p.PhotoPath != null).Select(p => p.PhotoPath!).Distinct()
                .ToListAsync(cancellationToken).ConfigureAwait(false))
            .Where(p => p.StartsWith(prefix, StringComparison.Ordinal)).Select(p => p[prefix.Length..]).ToHashSet(StringComparer.Ordinal);
        var cutoff = context.Now.UtcDateTime - MinAge;
        var deleted = 0;
        foreach (var (folder, owner) in new[] { (originals, (Func<string, string>)(name => name)), (sizes, SizedOwner) })
        {
            if (!folder.Exists)
                continue;
            foreach (var file in folder.EnumerateFiles())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (referenced.Contains(owner(file.Name)) || file.LastWriteTimeUtc > cutoff)
                    continue;
                try
                {
                    file.Delete();
                    deleted++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // In use or already gone: next run.
                }
            }
        }
        return new HousekeepingStepResult(deleted);
    }

    /// <summary>Sized copies are named <c>{original}-{width}.{ext}</c>; the original's name holds no dash.</summary>
    private static string SizedOwner(string name) => name.Split('-', 2)[0];
}
