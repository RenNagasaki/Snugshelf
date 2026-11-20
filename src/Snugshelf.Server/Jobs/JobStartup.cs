using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Data;

namespace Snugshelf.Server.Jobs;

/// <summary>Startschritt 10 (ARCHITECTURE §9): Jobs, die beim letzten Ende noch liefen, auf <c>Interrupted</c>.</summary>
public static class JobStartup
{
    public static async Task<int> InterruptRunningAsync(IDbContextFactory<SnugshelfDbContext> contexts, TimeProvider time, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        ArgumentNullException.ThrowIfNull(time);
        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.Jobs.Where(j => j.State == JobState.Running)
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.State, JobState.Interrupted)
                .SetProperty(j => j.Error, JobErrors.Restarted)
                .SetProperty(j => j.FinishedAt, now), cancellationToken).ConfigureAwait(false);
    }
}
