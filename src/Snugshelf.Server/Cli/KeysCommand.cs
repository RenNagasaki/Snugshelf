using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Notices;
using Snugshelf.Data.Security;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Database;
using Snugshelf.Server.Keys;
using Snugshelf.Server.Startup;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Streaming;

namespace Snugshelf.Server.Cli;

/// <summary>
/// <c>snugshelf keys rotate --now [--keep-logins]</c> (D33, D41, ARCHITECTURE §9 „Schlüssel“): Sofort-Rotation bei
/// gestopptem Server. Holt den Start-Lock (läuft der Server, Abbruch mit Exit-Code 75), weil es ohne
/// <c>--keep-logins</c> die Generation aller User erhöht und der Cache eines laufenden Servers davon nichts wüsste
/// (D45). Die Schlüssel laufen über dieselbe Verdrahtung wie im Host (<see cref="KeyServices"/>), sonst läse das CLI
/// den Data-Protection-Ring nicht. M3 beendet hier in derselben Transaktion alle offenen Sessions (D41).
/// </summary>
public static class KeysCommand
{
    public static async Task<int> RunAsync(IReadOnlyList<string> args, IConfiguration configuration, TextWriter output, TextWriter error,
        CancellationToken cancellationToken = default, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(error);
        var clock = time ?? TimeProvider.System;
        var options = args.Skip(1).ToHashSet(StringComparer.Ordinal);
        var known = options.All(o => o is "--now" or "--keep-logins");
        if (args.Count == 0 || args[0] != "rotate" || !options.Contains("--now") || !known || options.Count != args.Count - 1)
        {
            await error.WriteLineAsync(Usage).ConfigureAwait(false);
            return ExitCodes.Usage;
        }
        var revokeLogins = !options.Contains("--keep-logins");

        return await CliDatabase.RunAsync(configuration, DatabaseStartupMode.Command, takeLock: true, output, error, cancellationToken,
            (_, contexts) => RotateAsync(configuration, contexts, revokeLogins, output, error, clock, cancellationToken)).ConfigureAwait(false);
    }

    private static async Task<int> RotateAsync(IConfiguration configuration, IDbContextFactory<SnugshelfDbContext> contexts, bool revokeLogins,
        TextWriter output, TextWriter error, TimeProvider time, CancellationToken cancellationToken)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(SettingsLoader.Load(configuration));
        services.AddSingleton(time);
        services.AddSingleton<IJobLock>(new InProcessJobLock(EmptyAddonLockCatalog.Instance));
        services.AddSnugshelfKeys();
        // Dieselben Folgen einer neuen Generation wie im Host (IGenerationRaisedStep, D81 B-5).
        services.AddSnugshelfGenerationSteps();
        await using var provider = services.BuildServiceProvider();

        KeyRotationResult rotated;
        try
        {
            await provider.GetRequiredService<KeyStore>().LoadAsync(cancellationToken).ConfigureAwait(false);
            rotated = await provider.GetRequiredService<IKeyRotation>().RotateAsync(KeyRotationMode.Immediate, cancellationToken).ConfigureAwait(false);
        }
        catch (KeyStoreException e)
        {
            await error.WriteLineAsync("error: " + e.Message).ConfigureAwait(false);
            return ExitCodes.KeysUnusable;
        }

        var users = 0;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            if (revokeLogins)
                users = await AuthRevocation.RaiseAllGenerationsInDatabaseAsync(db, provider.GetServices<IGenerationRaisedStep>(), cancellationToken).ConfigureAwait(false);
            SecurityAuditService.Add(db, KeyRotationService.AuditEntry("cli", revokeLogins, rotated, null, null), time.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        using (var notices = new AdminNoticeService(contexts, CliEventBus.Instance, time))
        {
            await notices.RaiseAsync(AdminNoticeSeverity.Warning, KeyRotationService.NoticeCode, string.Empty,
                KeyRotationService.NoticeMessage("the command line", revokeLogins), cancellationToken).ConfigureAwait(false);
        }

        await output.WriteLineAsync($"Keys rotated: access token kid {rotated.AccessTokenKid}, media URL kid {rotated.MediaUrlKid}.").ConfigureAwait(false);
        await output.WriteLineAsync(revokeLogins
            ? $"All sign-ins and API keys were revoked ({users} users). Everyone signs in again."
            : "Sign-ins stay valid. Clients refresh their access tokens after the server starts.").ConfigureAwait(false);
        return ExitCodes.Ok;
    }

    private const string Usage =
        """
        Usage: snugshelf keys rotate --now [--keep-logins]

          rotate --now    Replace the signing keys immediately while the server is stopped. Old access tokens and
                          image URLs stop working. All sign-ins and API keys end as well, unless --keep-logins is given.
                          While the server runs, use POST /api/v1/admin/keys/rotate instead.
        """;
}
