using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Jobs;

namespace Snugshelf.Addons.Tmdb;

/// <summary>
/// Timer <c>anime-mapping</c>: queues the job when the stored mapping is missing or at least <see cref="MaxAge"/> old, a library is an
/// anime library and no such job waits or runs.
/// </summary>
internal sealed class AnimeMappingTimer(AnimeMappingStore store, ILibraryQuery libraries, IAddonJobScheduler jobs, AddonContext context) : IAddonTimer
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    public static readonly TimeSpan FirstRunAfter = TimeSpan.FromMinutes(2);

    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(1);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (await store.GetLoadedAtAsync(cancellationToken).ConfigureAwait(false) is { } loadedAt && context.TimeProvider.GetUtcNow() - loadedAt < MaxAge)
            return;
        if (await libraries.AnyWithSettingAsync(TmdbCatalogueLists.AnimeSetting, cancellationToken).ConfigureAwait(false))
            await jobs.EnqueueIfIdleAsync(AnimeNames.Mapping, cancellationToken).ConfigureAwait(false);
    }
}
