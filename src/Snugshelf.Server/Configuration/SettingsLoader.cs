using Microsoft.Extensions.Configuration;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Scheduling;

namespace Snugshelf.Server.Configuration;

/// <summary>Ergebnis von Startschritt 1: gültige Einstellungen oder die Liste aller Fehler.</summary>
public sealed class SettingsLoadResult
{
    private SettingsLoadResult(SnugshelfSettings? settings, TimeZoneInfo? timeZone, IReadOnlyList<string> errors)
    {
        Settings = settings;
        TimeZone = timeZone;
        Errors = errors;
    }

    public SnugshelfSettings? Settings { get; }

    /// <summary>Zeitzone der Zeitpläne (<c>Server:TimeZone</c>, sonst <c>TZ</c>, sonst UTC).</summary>
    public TimeZoneInfo? TimeZone { get; }

    public IReadOnlyList<string> Errors { get; }

    public bool IsValid => Errors.Count == 0;

    internal static SettingsLoadResult Valid(SnugshelfSettings settings, TimeZoneInfo timeZone) => new(settings, timeZone, []);

    internal static SettingsLoadResult Invalid(IReadOnlyList<string> errors) => new(null, null, errors);
}

/// <summary>Fehler beim Zugriff auf ungültige Einstellungen. Startschritt 1 fängt ihn nicht, er bricht vorher ab.</summary>
public sealed class InvalidSettingsException(IReadOnlyList<string> errors)
    : Exception("Invalid configuration:" + Environment.NewLine + string.Join(Environment.NewLine, errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}

/// <summary>Liest, ergänzt und prüft alle Einstellungen (ARCHITECTURE §9, D39). Reine Funktion der Konfiguration.</summary>
public static class SettingsLoader
{
    public static SettingsLoadResult Load(IConfiguration configuration, string? tzEnvironment = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var errors = new List<string>();
        var resolved = FileSecretResolver.Resolve(configuration, errors);

        SnugshelfSettings settings;
        try
        {
            settings = resolved.Get<SnugshelfSettings>() ?? new SnugshelfSettings();
        }
        catch (InvalidOperationException e)
        {
            // Der Binder meldet den ersten Wert, der sich nicht umwandeln lässt, samt Schlüssel.
            errors.Add(e.Message);
            return SettingsLoadResult.Invalid(errors);
        }

        ApplyDerivedDefaults(settings, resolved);
        SettingsValidator.Validate(settings, errors);
        var timeZone = CronPlan.ResolveZone(settings.Server.TimeZone, tzEnvironment ?? Environment.GetEnvironmentVariable("TZ"), errors);

        return errors.Count == 0 && timeZone is not null
            ? SettingsLoadResult.Valid(settings, timeZone)
            : SettingsLoadResult.Invalid(errors);
    }

    /// <summary>Pfade unter <c>/config</c> folgen einem verlegten <c>Paths:Config</c>, solange sie nicht selbst gesetzt sind.</summary>
    private static void ApplyDerivedDefaults(SnugshelfSettings settings, IConfiguration resolved)
    {
        settings.Paths.Config = FullPath(settings.Paths.Config);
        settings.Paths.Cache = FullPath(settings.Paths.Cache);
        settings.Paths.Transcode = FullPath(settings.Paths.Transcode);

        settings.Database.SqlitePath = string.IsNullOrWhiteSpace(resolved["Database:SqlitePath"])
            ? Path.Combine(settings.Paths.Config, "data", "snugshelf.db")
            : FullPath(settings.Database.SqlitePath);
        settings.Backup.Path = string.IsNullOrWhiteSpace(resolved["Backup:Path"])
            ? Path.Combine(settings.Paths.Config, "backups")
            : FullPath(settings.Backup.Path);
        // The binder appends configured list entries to the defaults; configured profiles replace them instead.
        var profiles = resolved.GetSection("LiveTv:Profiles");
        if (profiles.GetChildren().Any())
            settings.LiveTv.Profiles = profiles.Get<List<LiveTvProfile>>() ?? [];
    }

    private static string FullPath(string path) => string.IsNullOrWhiteSpace(path) ? path : Path.GetFullPath(path);
}
