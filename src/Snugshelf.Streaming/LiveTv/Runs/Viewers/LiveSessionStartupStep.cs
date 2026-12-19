using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Playback;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// Startup slot 11 (<see cref="StartupSlots.Sessions"/>), named <c>live-sessions</c> so it runs before <c>sessions</c> under
/// the ordinal name order (plan D-14): every open session with <c>Role = Live</c> ends <c>Timeout</c> in one transaction,
/// so the register loads them as ended and clients play again. No run or viewer survives a restart.
/// <c>EndedAt</c> is the restart time, an accepted difference to the <c>LastStreamedAt</c> rule of a timer timeout: the
/// write buffer cannot flush before the load.
/// </summary>
public sealed class LiveSessionStartupStep(IDbContextFactory<SnugshelfDbContext> contexts, TimeProvider time) : IStartupStep
{
    public const string StepName = "live-sessions";

    public int Slot => StartupSlots.Sessions;

    public string Name => StepName;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await PlaybackSessionCleanup.CloseOpenAsync(db, db.PlaybackSessions.Where(s => s.Role == PlaybackSessionRole.Live),
            SessionEndReason.Timeout, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
