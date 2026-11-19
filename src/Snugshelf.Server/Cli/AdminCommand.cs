using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Notices;
using Snugshelf.Data.Security;
using Snugshelf.Server.Database;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Users;

namespace Snugshelf.Server.Cli;

/// <summary>
/// <c>snugshelf admin …</c> (ARCHITECTURE §7 „Notzugang“, D38). Läuft auch bei laufendem Server
/// (<c>docker exec</c>), deshalb ohne Start-Lock: Ein Reset-Code hat keinen Zustand im Speicher, und das CLI ändert
/// weder Generation noch Sperre, das passiert erst beim Einlösen über <c>POST /auth/reset</c>.
/// </summary>
public static class AdminCommand
{
    /// <summary>Code des Hinweises an alle Admins nach einem Notzugang (Scope = User).</summary>
    public const string ResetViaCliNoticeCode = "auth.reset_via_cli";

    public static async Task<int> RunAsync(IReadOnlyList<string> args, IConfiguration configuration, TextWriter output, TextWriter error,
        CancellationToken cancellationToken = default, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        var clock = time ?? TimeProvider.System;
        var sub = args.Count > 0 ? args[0] : null;
        if (sub == "reset-password" && args.Count == 2)
        {
            return await CliDatabase.RunAsync(configuration, DatabaseStartupMode.Command, takeLock: false, output, error, cancellationToken,
                (_, contexts) => ResetPasswordAsync(contexts, args[1], output, error, clock, cancellationToken)).ConfigureAwait(false);
        }
        if (sub == "list" && args.Count == 1)
        {
            return await CliDatabase.RunAsync(configuration, DatabaseStartupMode.Command, takeLock: false, output, error, cancellationToken,
                (_, contexts) => ListAsync(contexts, output, cancellationToken)).ConfigureAwait(false);
        }

        await error.WriteLineAsync(Usage).ConfigureAwait(false);
        return ExitCodes.Usage;
    }

    private static async Task<int> ResetPasswordAsync(IDbContextFactory<SnugshelfDbContext> contexts, string name, TextWriter output, TextWriter error,
        TimeProvider time, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var nameKey = User.NormalizeName(name);
        var user = await db.Users.SingleOrDefaultAsync(u => u.NameKey == nameKey, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            // Systemuser haben einen NameKey, den kein Name erreicht. Ihr Anzeigename soll trotzdem eine klare Meldung geben.
            var system = await db.Users.AnyAsync(u => u.IsSystem && u.Name == name.Trim(), cancellationToken).ConfigureAwait(false);
            await error.WriteLineAsync(system
                ? $"error: '{name}' is a system user and cannot sign in."
                : $"error: no user named '{name}'.").ConfigureAwait(false);
            return ExitCodes.Usage;
        }
        if (user.IsSystem)
        {
            await error.WriteLineAsync($"error: '{name}' is a system user and cannot sign in.").ConfigureAwait(false);
            return ExitCodes.Usage;
        }

        var now = time.GetUtcNow();
        var (code, row) = await ResetCodes.IssueAsync(db, user.Id, now, ResetCodes.CliLifetime, cancellationToken).ConfigureAwait(false);
        // Ohne IP: Wer den Container ausführen kann, ist Betreiber.
        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.ResetViaCli, new JsonObject { ["codeId"] = row.Id.ToString() }, user.Id), now);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Eigener Prozess: kein SSE-Event, der Hinweis erscheint beim nächsten Laden von /admin/notices.
        using (var notices = new AdminNoticeService(contexts, NoEvents.Instance, time))
        {
            await notices.RaiseAsync(AdminNoticeSeverity.Warning, ResetViaCliNoticeCode, user.Id.ToString(),
                $"An emergency password reset code for user {user.Id} was created on the command line.", cancellationToken).ConfigureAwait(false);
        }

        if (user.Disabled)
            await error.WriteLineAsync($"warning: '{user.Name}' is disabled. The code works, but the user stays disabled.").ConfigureAwait(false);
        // Nur auf stdout, nie ins Log oder in eine Datei (§7).
        await output.WriteLineAsync($"Reset code for '{user.Name}' (valid until {row.ExpiresAt:u}, redeem with POST /api/v1/auth/reset):").ConfigureAwait(false);
        await output.WriteLineAsync(code).ConfigureAwait(false);
        return ExitCodes.Ok;
    }

    private static async Task<int> ListAsync(IDbContextFactory<SnugshelfDbContext> contexts, TextWriter output, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var admins = await db.Users.AsNoTracking().Where(u => u.Role == UserRole.Admin && !u.IsSystem)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (admins.Count == 0)
            await output.WriteLineAsync("No admins.").ConfigureAwait(false);
        foreach (var admin in admins.OrderBy(a => a.NameKey, StringComparer.Ordinal))
            await output.WriteLineAsync($"{admin.Name}\t{admin.Id}\t{(admin.Disabled ? "disabled" : "active")}").ConfigureAwait(false);
        return ExitCodes.Ok;
    }

    private sealed class NoEvents : IEventBus
    {
        public static readonly NoEvents Instance = new();

        public void Publish(IDomainEvent domainEvent)
        {
        }

        public IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : IDomainEvent => new Unsubscribe();

        private sealed class Unsubscribe : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    private const string Usage =
        """
        Usage: snugshelf admin <command>

          reset-password <user>   Print a one-time reset code (valid 1 h) for the user. Works while the server runs.
                                  Redeem it with POST /api/v1/auth/reset. The code is shown only here.
          list                    List the admins.
        """;
}
