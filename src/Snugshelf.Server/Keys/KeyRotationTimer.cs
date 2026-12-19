using System.Text.Json.Nodes;
using Snugshelf.Core.Security;
using Snugshelf.Server.Timers;

namespace Snugshelf.Server.Keys;

/// <summary>
/// Timer <c>key-rotation</c> (D54): prüft stündlich, ob JWT- und HMAC-Schlüssel <see cref="KeyStore.RotationInterval"/>
/// alt sind, rotiert dann mit 48 h Überlappung und schreibt <c>KeysRotated</c> mit <c>source=timer</c> ins
/// Sicherheits-Audit. Nebenbei fallen abgelaufene Schlüssel aus der Datei. Stündlich statt alle 90 Tage, damit ein
/// Neustart oder eine verstellte Uhr den Termin nur um höchstens eine Stunde verschiebt. Das Audit wird erst beim
/// Schreiben aufgelöst: Der OpenAPI-Export baut alle Timer ohne DB.
/// </summary>
public sealed class KeyRotationTimer(KeyStore keys, IServiceProvider services) : IScheduledTimer
{
    public const string TimerName = "key-rotation";

    public string Name => TimerName;

    public string Cron => "7 * * * *";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (await keys.RotateIfDueAsync(cancellationToken).ConfigureAwait(false) is not { } result)
            return;

        var detail = new JsonObject
        {
            ["source"] = "timer",
            ["accessTokenKid"] = result.AccessTokenKid,
            ["mediaUrlKid"] = result.MediaUrlKid,
        };
        var audit = services.GetRequiredService<ISecurityAudit>();
        await audit.WriteAsync(new SecurityAuditEntry(SecurityAuditKind.KeysRotated, detail), cancellationToken).ConfigureAwait(false);
    }
}
