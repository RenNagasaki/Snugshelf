using System.Net;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Options;
using Snugshelf.Server.Configuration;

namespace Snugshelf.Server.Http;

/// <summary>
/// Ein Endpunkt aus <c>Http:BindAddress</c> und <c>Http:Port</c> (D15). Mit <c>Http:CertificatePath</c> eigenes TLS:
/// Das Zertifikat kommt bei jedem Handshake aus <see cref="TlsCertificateStore"/>, geladen in Startschritt 14 und
/// danach bei jeder Dateiänderung neu (§11). Kestrel liest diese Optionen erst beim Öffnen des Ports (Schritt 16).
/// </summary>
public sealed class KestrelSetup(SettingsLoadResult settings, TlsCertificateStore certificates) : IConfigureOptions<KestrelServerOptions>
{
    public void Configure(KestrelServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        // Ungültige Einstellungen: Startschritt 1 bricht vor dem Öffnen des Ports ab.
        if (settings.Settings is not { } s)
            return;

        options.AddServerHeader = false;
        options.Listen(IPAddress.Parse(s.Http.BindAddress), s.Http.Port, listen =>
        {
            if (certificates.Enabled)
                listen.UseHttps(https => ConfigureHttps(https, certificates));
        });
    }

    /// <summary>Auch für den Reload-Test mit echtem Kestrel.</summary>
    internal static void ConfigureHttps(HttpsConnectionAdapterOptions https, TlsCertificateStore certificates) =>
        https.ServerCertificateSelector = certificates.ServerCertificateSelector;
}
