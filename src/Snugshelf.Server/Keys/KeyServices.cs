using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Snugshelf.Core.Security;
using Snugshelf.Server.Audit;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Timers;

namespace Snugshelf.Server.Keys;

/// <summary>Verdrahtung der Schlüsselverwaltung (M0 T8).</summary>
public static class KeyServices
{
    /// <summary>Fester Anwendungsname: Ohne ihn hinge der Ring am Installationspfad und ein verschobenes Image läse ihn nicht mehr.</summary>
    public const string ApplicationName = "snugshelf";

    public static IServiceCollection AddSnugshelfKeys(this IServiceCollection services)
    {
        // Data Protection in /config/keys. Unter Linux ohne ProtectKeysWith…, der Ring liegt im Klartext (ARCHITECTURE §9).
        services.AddDataProtection()
            .SetApplicationName(ApplicationName)
            .SetDefaultKeyLifetime(KeyStore.RotationInterval);
        // Über SettingsLoadResult statt SnugshelfSettings: Der Hosted Service von Data Protection liest die Optionen auch
        // dort, wo es keine gültige Konfiguration gibt (OpenAPI-Export ohne Startschritte). Der echte Start bricht in
        // Schritt 1 ab, lange bevor Data Protection etwas schreibt.
        services.AddOptions<KeyManagementOptions>()
            .Configure<SettingsLoadResult, ILoggerFactory>((o, result, loggers) =>
            {
                if (result.Settings is { } settings)
                    o.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(KeyFiles.DirectoryFor(settings.Paths.Config)), loggers);
            });

        services.AddSingleton<KeyStore>();
        services.AddSingleton<ISigningKeys>(sp => sp.GetRequiredService<KeyStore>());
        services.AddSingleton<IKeyRotation>(sp => sp.GetRequiredService<KeyStore>());
        services.AddSingleton<IPseudonymizer>(sp => sp.GetRequiredService<KeyStore>());
        services.AddSingleton<IScheduledTimer, KeyRotationTimer>();
        // Bis T10 nur ins Log.
        services.AddSingleton<ISecurityAudit, LoggingSecurityAudit>();
        return services;
    }
}
