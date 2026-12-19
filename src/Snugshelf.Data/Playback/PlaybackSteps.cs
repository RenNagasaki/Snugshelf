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
    public Task WriteAsync(Guid userId, Guid showId, ShowPrefsChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var audio = PlaybackLanguages.Normalize(change.AudioLang);
        var subtitle = PlaybackLanguages.Normalize(change.SubtitleLang);
        if (audio is null && change.SubtitleMode is null && subtitle is null)
            return Task.CompletedTask;
        return UpsertAsync(userId, showId, row =>
        {
            if (audio is not null)
                row.AudioLang = audio;
            if (change.SubtitleMode is { } mode)
                row.SubtitleMode = mode;
            if (subtitle is not null)
                row.SubtitleLang = subtitle;
        }, cancellationToken);
    }

    public async Task ReplaceAsync(Guid userId, Guid showId, ShowPrefsView prefs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prefs);
        if (prefs.AudioLang is null && prefs.SubtitleMode is null && prefs.SubtitleLang is null)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await db.UserShowPrefs.Where(p => p.UserId == userId && p.ShowId == showId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            return;
        }
        await UpsertAsync(userId, showId, row =>
        {
            row.AudioLang = prefs.AudioLang;
            row.SubtitleMode = prefs.SubtitleMode;
            row.SubtitleLang = prefs.SubtitleLang;
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task UpsertAsync(Guid userId, Guid showId, Action<UserShowPrefs> apply, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var row = await db.UserShowPrefs.SingleOrDefaultAsync(p => p.UserId == userId && p.ShowId == showId, cancellationToken).ConfigureAwait(false);
            if (row is null)
            {
                row = new UserShowPrefs { UserId = userId, ShowId = showId };
                db.UserShowPrefs.Add(row);
            }
            apply(row);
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
