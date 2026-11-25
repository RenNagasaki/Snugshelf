using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.Data.Users;

namespace Snugshelf.Data.Cleanup;

/// <summary>
/// Löschtabelle (ARCHITECTURE §7, D37, D51, D105 (4)): Behalten-Markierungen ohne <c>Locked</c> löschen (Lösch-Audit
/// <c>KeepRemoved</c>), mit <c>Locked</c> an den Systemuser <c>deleted</c> (<c>KeepTransferred</c>), je mit
/// <c>Detail.subject</c> = Audit-Pseudonym und <c>ActorId</c> = löschender Admin. <c>CleanupRuleUser</c> löschen, eine
/// Regel mit fester Auswahl geht dadurch in den DryRun. <c>CleanupAuditEntry.ActorId</c> des Users auf <c>null</c> mit
/// <c>Detail.actor</c>. <see cref="Order"/> 30, vor dem Sicherheits-Audit.
/// </summary>
internal sealed class CleanupUserDeletionStep : IUserDeletionStep
{
    public IReadOnlyList<string> Tables { get; } = ["KeepMark", "CleanupRuleUser", "CleanupAuditEntry"];

    public int Order => 30;

    public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var pseudonym = context.Pseudonymizer.Pseudonymize(PseudonymPurpose.Audit, context.UserId);
        var now = SnugshelfDbContext.TruncateToMicroseconds(context.Now);

        // Vorhandene Audit-Zeilen zuerst, damit die neuen unten den löschenden Admin als ActorId behalten.
        foreach (var row in await db.CleanupAuditEntries.Where(a => a.ActorId == context.UserId).ToListAsync(cancellationToken).ConfigureAwait(false))
        {
            var detail = (JsonNode.Parse(row.Detail) as JsonObject) ?? [];
            detail["actor"] = pseudonym;
            row.Detail = detail.ToJsonString();
            row.ActorId = null;
        }

        var marks = await db.KeepMarks.Where(k => k.UserId == context.UserId).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var mark in marks)
        {
            db.CleanupAuditEntries.Add(new CleanupAuditEntry
            {
                ItemId = mark.ItemId,
                Action = mark.Locked ? CleanupAuditAction.KeepTransferred : CleanupAuditAction.KeepRemoved,
                ActorId = context.ActorId,
                At = now,
                Detail = new JsonObject
                {
                    ["subject"] = pseudonym,
                    ["itemId"] = mark.ItemId.ToString("D"),
                    ["keepMarkId"] = mark.Id.ToString("D"),
                }.ToJsonString(),
            });
            if (mark.Locked)
                mark.UserId = SystemUsers.DeletedId;
            else
                db.KeepMarks.Remove(mark);
        }

        var explicitRules = await (from link in db.CleanupRuleUsers
                                   join rule in db.CleanupRules on link.RuleId equals rule.Id
                                   where link.UserId == context.UserId && rule.UserSet == CleanupUserSet.Explicit
                                   select rule.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        await db.CleanupRuleUsers.Where(u => u.UserId == context.UserId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await CleanupRuleTransitions.ToDryRunAsync(db, explicitRules, CleanupDryRunReasons.UserSetChanged, now, cancellationToken).ConfigureAwait(false);
    }
}
