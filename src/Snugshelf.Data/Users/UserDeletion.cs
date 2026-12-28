using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Security;

namespace Snugshelf.Data.Users;

/// <summary>Angaben zu einer Löschung eines Users, die jeder Schritt sieht.</summary>
public sealed record UserDeletionContext(
    Guid UserId,
    Guid ActorId,
    bool PurgeHistory,
    IPseudonymizer Pseudonymizer,
    DateTimeOffset Now)
{
    /// <summary>Side effects outside the DB (files) that the caller runs after its commit, never before.</summary>
    public IList<Lifecycle.IAfterCommit> AfterCommit { get; } = [];
}

/// <summary>
/// Ein Schritt beim Löschen eines Users (ARCHITECTURE §7 „Was beim Löschen mit jeder User-Tabelle passiert“, D37).
/// Jeder Schritt nennt die Tabellen, für die er die Regel umsetzt. Ein Test verlangt für jede Tabelle mit Bezug auf
/// einen User einen Schritt, damit spätere Tabellen nicht durchrutschen. Spätere Module (Sessions M3, Behalten M4,
/// Import M3.5) bringen ihre eigenen Schritte mit. Alle Schritte arbeiten im Kontext des Aufrufers, gespeichert wird
/// zusammen mit dem Löschen des Users in einer Transaktion.
/// </summary>
public interface IUserDeletionStep
{
    /// <summary>Tabellen (Entity-Namen), deren Regel dieser Schritt umsetzt.</summary>
    IReadOnlyList<string> Tables { get; }

    /// <summary>
    /// Smaller first. The addons' callbacks before the deletion come first (0), while every row of the user is readable; then
    /// ending the sessions (10), before everything else of the core.
    /// </summary>
    int Order { get; }

    Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken);
}

/// <summary>Die Schritte für die Tabellen des Kerns (M0, ab M2 die Historie aus <c>Data/History</c>, ab M3 die Sessions aus <c>Data/Playback</c>).</summary>
public static class CoreUserDeletionSteps
{
    public static IReadOnlyList<IUserDeletionStep> All { get; } =
    [
        new Playback.PlaybackUserDeletionStep(),
        new LiveTv.LiveTvUserDeletionStep(),
        new DevicesStep(),
        new PasswordResetCodesStep(),
        new InvitationsStep(),
        new DeviceCodesStep(),
        new Cleanup.CleanupUserDeletionStep(),
        new AdminNoticesStep(),
        new LibraryAccessStep(),
        new SecurityAuditStep(),
        new History.HistoryUserDeletionStep(),
        new Import.ImportUserDeletionStep(),
        new Playlists.PlaylistUserDeletionStep(),
        new Playlists.WatchlistWishUserDeletionStep(),
        new Requests.RequestUserDeletionStep(),
        new SocialUserDeletionStep(),
        new Addons.AddonUserDeletionStep(),
    ];

    /// <summary>
    /// <c>Device</c> löschen, <c>RefreshToken</c> hängen per FK <c>CASCADE</c> daran (D57). API keys go before their
    /// devices (D138).
    /// </summary>
    private sealed class DevicesStep : IUserDeletionStep
    {
        public IReadOnlyList<string> Tables { get; } = ["ApiKey", "Device", "RefreshToken"];

        public int Order => 20;

        public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
        {
            var devices = await db.Devices.Where(d => d.UserId == context.UserId).ToListAsync(cancellationToken).ConfigureAwait(false);
            var ids = devices.Select(d => d.Id).ToList();
            var tokens = await db.RefreshTokens.Where(t => ids.Contains(t.DeviceId)).ToListAsync(cancellationToken).ConfigureAwait(false);
            db.RefreshTokens.RemoveRange(tokens);
            db.ApiKeys.RemoveRange(await db.ApiKeys.Where(k => k.UserId == context.UserId || ids.Contains(k.DeviceId))
                .ToListAsync(cancellationToken).ConfigureAwait(false));
            db.Devices.RemoveRange(devices);
        }
    }

    private sealed class PasswordResetCodesStep : IUserDeletionStep
    {
        public IReadOnlyList<string> Tables { get; } = ["PasswordResetCode"];

        public int Order => 30;

        public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken) =>
            db.PasswordResetCodes.RemoveRange(await db.PasswordResetCodes.Where(c => c.UserId == context.UserId)
                .ToListAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary><c>CreatedBy</c> auf <c>null</c>, offene Einladungen bleiben gültig.</summary>
    private sealed class InvitationsStep : IUserDeletionStep
    {
        public IReadOnlyList<string> Tables { get; } = ["Invitation"];

        public int Order => 40;

        public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
        {
            foreach (var invitation in await db.Invitations.Where(i => i.CreatedBy == context.UserId).ToListAsync(cancellationToken).ConfigureAwait(false))
                invitation.CreatedBy = null;
        }
    }

    /// <summary><c>ApprovedBy</c> to <c>null</c>; such a code can no longer be redeemed (D138).</summary>
    private sealed class DeviceCodesStep : IUserDeletionStep
    {
        public IReadOnlyList<string> Tables { get; } = ["DeviceCode"];

        public int Order => 40;

        public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
        {
            foreach (var code in await db.DeviceCodes.Where(c => c.ApprovedBy == context.UserId).ToListAsync(cancellationToken).ConfigureAwait(false))
                code.ApprovedBy = null;
        }
    }

    /// <summary><c>UserLibraryAccess</c> löschen (Tabelle ARCHITECTURE §7).</summary>
    private sealed class LibraryAccessStep : IUserDeletionStep
    {
        public IReadOnlyList<string> Tables { get; } = ["UserLibraryAccess"];

        public int Order => 40;

        public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken) =>
            db.UserLibraryAccess.RemoveRange(await db.UserLibraryAccess.Where(a => a.UserId == context.UserId)
                .ToListAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary><c>AcknowledgedBy</c> hat keinen FK (DATA_MODEL), deshalb setzt der Schritt ihn selbst auf <c>null</c>.</summary>
    private sealed class AdminNoticesStep : IUserDeletionStep
    {
        public IReadOnlyList<string> Tables { get; } = ["AdminNotice"];

        public int Order => 40;

        public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
        {
            foreach (var notice in await db.AdminNotices.Where(n => n.AcknowledgedBy == context.UserId).ToListAsync(cancellationToken).ConfigureAwait(false))
                notice.AcknowledgedBy = null;
        }
    }

    /// <summary>
    /// <c>UserId</c> und <c>ActorId</c> auf <c>null</c>, dafür das Audit-Pseudonym in <c>Detail.subject</c> bzw.
    /// <c>Detail.actor</c> (D37). So bleibt erkennbar, ob er Betroffener oder Handelnder war.
    /// </summary>
    private sealed class SecurityAuditStep : IUserDeletionStep
    {
        public IReadOnlyList<string> Tables { get; } = ["SecurityAudit"];

        public int Order => 50;

        public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
        {
            var pseudonym = context.Pseudonymizer.Pseudonymize(PseudonymPurpose.Audit, context.UserId);
            var rows = await db.SecurityAudits.Where(a => a.UserId == context.UserId || a.ActorId == context.UserId)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var row in rows)
            {
                var detail = (JsonNode.Parse(row.Detail) as JsonObject) ?? [];
                if (row.UserId == context.UserId)
                {
                    detail["subject"] = pseudonym;
                    row.UserId = null;
                }
                if (row.ActorId == context.UserId)
                {
                    detail["actor"] = pseudonym;
                    row.ActorId = null;
                }
                row.Detail = detail.ToJsonString();
            }
        }
    }
}
