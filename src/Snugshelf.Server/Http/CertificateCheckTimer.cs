using System.Globalization;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notices;
using Snugshelf.Server.Timers;

namespace Snugshelf.Server.Http;

/// <summary>
/// Timer <c>certificate-check</c> (D54, §11): stündlich, nur mit eigenem TLS. Lädt ein geändertes Zertifikat neu (Rückfall
/// zum Watcher) und meldet ab <see cref="WarnBefore"/> vor Ablauf einen Admin-Hinweis, nach Ablauf als Fehler. Ein
/// Hinweis kommt je Zertifikat und Anlass höchstens einmal am Tag, sonst öffnete jede Stunde einen bestätigten neu.
/// </summary>
/// <remarks>
/// <see cref="IAdminNotices"/> erst beim Lauf: Der OpenAPI-Export baut alle Timer ohne gültige Einstellungen und ohne DB.
/// </remarks>
public sealed class CertificateCheckTimer(TlsCertificateStore store, IServiceProvider services, TimeProvider time) : IScheduledTimer
{
    public const string TimerName = "certificate-check";
    public const string ExpiringCode = "tls.certificate_expiring";
    public const string ReloadFailedCode = "tls.certificate_reload_failed";

    public static readonly TimeSpan WarnBefore = TimeSpan.FromDays(14);

    internal static readonly TimeSpan RepeatAfter = TimeSpan.FromDays(1);

    private readonly Dictionary<string, DateTimeOffset> _lastRaised = new(StringComparer.Ordinal);

    public string Name => TimerName;

    public string Cron => "41 * * * *";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (!store.Enabled)
            return;
        var now = time.GetUtcNow();
        var notices = services.GetRequiredService<IAdminNotices>();

        if (store.ReloadIfChanged() == CertificateReload.Failed && Due($"reload:{store.LastReloadError}", now))
        {
            await notices.RaiseAsync(AdminNoticeSeverity.Error, ReloadFailedCode, string.Empty,
                $"The TLS certificate file changed but cannot be loaded, the server keeps the previous certificate: {store.LastReloadError}",
                cancellationToken).ConfigureAwait(false);
        }

        if (store.Current is not { } certificate)
            return;
        var notAfter = TlsCertificateStore.NotAfter(certificate);
        var left = notAfter - now;
        if (left > WarnBefore || !Due($"expiry:{certificate.Thumbprint}", now))
            return;

        var expired = left <= TimeSpan.Zero;
        var when = notAfter.ToString("u", CultureInfo.InvariantCulture);
        var message = expired
            ? $"The TLS certificate ({certificate.Subject}) expired at {when}. Clients reject the connection. Replace the file at Http:CertificatePath, the server reloads it."
            : $"The TLS certificate ({certificate.Subject}) expires at {when}, in {Math.Max(1, (int)Math.Ceiling(left.TotalDays))} days. Replace the file at Http:CertificatePath, the server reloads it.";
        await notices.RaiseAsync(expired ? AdminNoticeSeverity.Error : AdminNoticeSeverity.Warning, ExpiringCode, string.Empty, message, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Ein Timer-Lauf überlappt sich nie mit dem nächsten (TimerScheduler), deshalb ohne Lock.</summary>
    private bool Due(string key, DateTimeOffset now)
    {
        if (_lastRaised.TryGetValue(key, out var last) && now - last < RepeatAfter)
            return false;
        _lastRaised[key] = now;
        return true;
    }
}
