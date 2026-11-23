using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Data.Playback;

/// <summary>
/// Restore-Nachlauf (Startschritt 9, D52, D81 M-2): schließt alle offenen Sessions aus dem Archiv mit
/// <see cref="SessionEndReason.Revoked"/>, immer, auch mit <c>--keep-logins</c>. Sie zeigen auf einen Stand von früher.
/// </summary>
public sealed class PlaybackRestoreStep(TimeProvider time) : IRestoreFollowUpStep
{
    public string Name => "closedSessions";

    public int Order => 10;

    public async Task<RestoreFollowUpStepResult> RunAsync(SnugshelfDbContext db, RestoreFollowUpContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var closed = await PlaybackSessionCleanup.CloseOpenAsync(db, db.PlaybackSessions, SessionEndReason.Revoked, time.GetUtcNow(), cancellationToken)
            .ConfigureAwait(false);
        return new RestoreFollowUpStepResult(closed);
    }
}

/// <summary>Upsert von <c>UserShowPrefs</c> (D81, B-8), <c>null</c>-Felder bleiben. Ein paralleler Insert wird einmal wiederholt.</summary>
public sealed class ShowPrefsWriter(IDbContextFactory<SnugshelfDbContext> contexts) : IShowPrefsWriter
{
    public async Task WriteAsync(Guid userId, Guid showId, string? audioLang, SubtitleMode? subtitleMode, CancellationToken cancellationToken)
    {
        var language = PlaybackLanguages.Normalize(audioLang);
        if (language is null && subtitleMode is null)
            return;
        for (var attempt = 1; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var row = await db.UserShowPrefs.SingleOrDefaultAsync(p => p.UserId == userId && p.ShowId == showId, cancellationToken).ConfigureAwait(false);
            if (row is null)
            {
                row = new UserShowPrefs { UserId = userId, ShowId = showId };
                db.UserShowPrefs.Add(row);
            }
            if (language is not null)
                row.AudioLang = language;
            if (subtitleMode is not null)
                row.SubtitleMode = subtitleMode;
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (DbUpdateException) when (attempt == 1)
            {
            }
        }
    }
}
