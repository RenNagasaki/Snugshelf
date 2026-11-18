using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;
using Snugshelf.Server.Configuration;

namespace Snugshelf.Server.Http;

/// <summary>
/// Ein Endpunkt aus <c>Http:BindAddress</c> und <c>Http:Port</c> (D15). Mit <c>Http:CertificatePath</c> eigenes TLS
/// (PFX mit Passwort oder PEM mit privatem Schlüssel). Reload bei Dateiänderung und Ablauf-Hinweis kommen mit T9.
/// </summary>
public sealed class KestrelSetup(SettingsLoadResult settings) : IConfigureOptions<KestrelServerOptions>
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
            if (s.Http.UsesTls)
                listen.UseHttps(LoadCertificate(s.Http.CertificatePath!, s.Http.CertificateKeyPath, s.Http.CertificatePassword));
        });
    }

    internal static X509Certificate2 LoadCertificate(string path, string? privateKeyPath, string? password)
    {
        var extension = Path.GetExtension(path);
        if (extension.Equals(".pfx", StringComparison.OrdinalIgnoreCase) || extension.Equals(".p12", StringComparison.OrdinalIgnoreCase))
            return X509CertificateLoader.LoadPkcs12FromFile(path, password);
        return string.IsNullOrWhiteSpace(privateKeyPath)
            ? X509Certificate2.CreateFromPemFile(path)
            : X509Certificate2.CreateFromPemFile(path, privateKeyPath);
    }
}
