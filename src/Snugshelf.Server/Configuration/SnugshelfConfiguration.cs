using Microsoft.Extensions.Configuration;

namespace Snugshelf.Server.Configuration;

/// <summary>
/// Konfigurationsquellen (ARCHITECTURE §9): <c>settings.json</c> in <c>Paths:Config</c>, darüber Umgebungsvariablen mit
/// dem Präfix <c>SNUGSHELF__</c>. Host und CLI nutzen dieselben Quellen, damit z. B. <c>healthcheck</c> denselben Port liest.
/// </summary>
public static class SnugshelfConfiguration
{
    public const string EnvironmentPrefix = "SNUGSHELF__";
    public const string DefaultConfigDirectory = "/config";
    public const string SettingsFileName = "settings.json";

    /// <summary>Ordner von <c>settings.json</c>. Er kommt nur aus der Umgebung, die Datei kann sich nicht selbst verlegen.</summary>
    public static string ConfigDirectory()
    {
        var fromEnv = Environment.GetEnvironmentVariable(EnvironmentPrefix + "Paths__Config");
        return Path.GetFullPath(string.IsNullOrWhiteSpace(fromEnv) ? DefaultConfigDirectory : fromEnv);
    }

    /// <summary>Ersetzt alle bisherigen Quellen durch die von Snugshelf (keine appsettings, keine Env ohne Präfix).</summary>
    public static void UseSnugshelfSources(this IConfigurationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Sources.Clear();
        builder.AddSnugshelfSources();
    }

    public static IConfigurationBuilder AddSnugshelfSources(this IConfigurationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder
            .AddJsonFile(Path.Combine(ConfigDirectory(), SettingsFileName), optional: true, reloadOnChange: false)
            .AddEnvironmentVariables(EnvironmentPrefix);
    }
}
