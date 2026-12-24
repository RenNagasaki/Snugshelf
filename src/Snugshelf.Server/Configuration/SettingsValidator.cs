using System.Net;
using Snugshelf.Core.Scheduling;
using Serilog.Events;
using Snugshelf.Core.Configuration;

namespace Snugshelf.Server.Configuration;

/// <summary>
/// Prüft alle Einstellungen beim Start (Schritt 1) und sammelt jeden Fehler, damit der Betreiber alles auf einmal sieht.
/// Normalisiert nebenbei <c>Http:BaseUrl</c> (führender, kein abschließender Schrägstrich).
/// Ob die Datenbank erreichbar und passend ist, prüft Startschritt 4.
/// </summary>
public static class SettingsValidator
{
    private static readonly string[] Providers = ["postgres", "sqlite"];
    private static readonly string[] HardwareModes = ["none", "nvenc", "vaapi", "qsv"];

    public static void Validate(SnugshelfSettings s, ICollection<string> errors)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(errors);
        var v = new Collector(errors);

        // Http
        v.Range("Http:Port", s.Http.Port, 1, 65535);
        if (!IPAddress.TryParse(s.Http.BindAddress, out _))
            v.Add("Http:BindAddress", $"'{s.Http.BindAddress}' is not an IP address (e.g. 0.0.0.0 or ::).");
        if (!s.Http.UsesTls && (!string.IsNullOrWhiteSpace(s.Http.CertificateKeyPath) || !string.IsNullOrWhiteSpace(s.Http.CertificatePassword)))
            v.Add("Http:CertificatePath", "is required when Http:CertificateKeyPath or Http:CertificatePassword is set.");
        foreach (var origin in SettingList.Split(s.Http.CorsOrigins))
        {
            if (!IsOrigin(origin))
                v.Add("Http:CorsOrigins", $"'{origin}' is not an origin (scheme://host[:port], no path).");
        }
        v.Networks("Http:TrustedProxies", s.Http.TrustedProxies);
        v.Networks("Http:LocalNetworks", s.Http.LocalNetworks);
        s.Http.BaseUrl = NormalizeBaseUrl(s.Http.BaseUrl, v);
        foreach (var (name, policy) in s.Http.RateLimits.ByName())
            v.Range($"Http:RateLimits:{name}:PermitLimit", policy.PermitLimit, RateLimitSettings.MinPermitLimit, RateLimitSettings.MaxPermitLimit);

        // Database
        if (!Providers.Contains(s.Database.Provider, StringComparer.OrdinalIgnoreCase))
            v.Add("Database:Provider", $"'{s.Database.Provider}' is not supported (postgres or sqlite).");
        else
            s.Database.Provider = s.Database.Provider.ToLowerInvariant();
        // Kein stiller Rückfall auf SQLite, sonst landen die Daten unbemerkt in einer Datei (DATABASE.md).
        if (s.Database.Provider == "postgres" && string.IsNullOrWhiteSpace(s.Database.ConnectionString))
        {
            v.Add("Database:ConnectionString", "is required for Database:Provider=postgres. Either set it (or Database:ConnectionString_FILE), "
                + "or choose Database:Provider=sqlite for a single-file database.");
        }
        if (s.Database.Provider == "sqlite")
            v.Required("Database:SqlitePath", s.Database.SqlitePath);

        // Paths
        v.Required("Paths:Config", s.Paths.Config);
        v.Required("Paths:Cache", s.Paths.Cache);
        v.Required("Paths:Transcode", s.Paths.Transcode);

        // Setup (D18): Benutzer und Passwort nur gemeinsam
        if (string.IsNullOrWhiteSpace(s.Setup.AdminUser) != string.IsNullOrEmpty(s.Setup.AdminPassword))
            v.Add("Setup:AdminUser", "Setup:AdminUser and Setup:AdminPassword(_FILE) must be set together.");
        else if (!string.IsNullOrWhiteSpace(s.Setup.AdminUser))
        {
            if (Auth.AccountRules.CheckName(s.Setup.AdminUser) is not null)
                v.Add("Setup:AdminUser", $"must have 1 to {Core.Entities.User.MaxNameLength} characters without control characters.");
            if (Auth.AccountRules.CheckPassword(s.Setup.AdminPassword) is not null)
                v.Add("Setup:AdminPassword", $"must have {Auth.AccountRules.MinPasswordLength} to {Auth.AccountRules.MaxPasswordLength} characters.");
        }

        v.Networks("Admin:AllowedNetworks", s.Admin.AllowedNetworks);

        // Auth
        v.Range("Auth:RefreshReuseSeconds", s.Auth.RefreshReuseSeconds, 1, 3600);
        v.Range("Auth:RefreshDays", s.Auth.RefreshDays, 1, 3650);
        v.Range("Auth:InviteDays", s.Auth.InviteDays, 1, 365);
        v.Range("Auth:ResetHours", s.Auth.ResetHours, 1, 24 * 30);

        // Playback
        v.Range("Playback:ActiveStreamSeconds", s.Playback.ActiveStreamSeconds, 1, 86400);
        v.Range("Playback:PausedActiveMinutes", s.Playback.PausedActiveMinutes, 1, 1440);
        v.Range("Playback:StreamIdleHours", s.Playback.StreamIdleHours, 1, 24 * 30);
        v.Range("Playback:SessionRetentionDays", s.Playback.SessionRetentionDays, 1, 3650);
        if (s.Playback.ServerMaxTranscodes is < 0)
            v.Add("Playback:ServerMaxTranscodes", "must be 0 (unlimited) or greater.");
        v.Range("Playback:WatchedPercent", s.Playback.WatchedPercent, 1, 100);
        v.Range("Playback:ResumeMinSeconds", s.Playback.ResumeMinSeconds, 0, 86400);
        v.Range("Playback:StallSeconds", s.Playback.StallSeconds, 5, 60);

        // Transcode
        if (!HardwareModes.Contains(s.Transcode.Hardware, StringComparer.OrdinalIgnoreCase))
            v.Add("Transcode:Hardware", $"'{s.Transcode.Hardware}' is not supported (none, nvenc, vaapi or qsv).");
        else
            s.Transcode.Hardware = s.Transcode.Hardware.ToLowerInvariant();
        if (s.Transcode.MaxSizeGb is <= 0)
            v.Add("Transcode:MaxSizeGb", "must be greater than 0 or empty.");
        v.Range("Transcode:SegmentsAhead", s.Transcode.SegmentsAhead, 2, 30);
        v.Range("Transcode:KeepBehindSeconds", s.Transcode.KeepBehindSeconds, 30, 600);

        // Library
        v.Range("Library:MissingGraceDays", s.Library.MissingGraceDays, 0, 3650);
        v.Range("Library:MassLossPercent", s.Library.MassLossPercent, 1, 100);
        v.Range("Library:MassLossFiles", s.Library.MassLossFiles, 1, int.MaxValue);

        v.Range("Import:ScanWaitHours", s.Import.ScanWaitHours, 0, 24 * 30);
        v.Range("Feeds:FetchInterval", s.Feeds.FetchInterval, FeedsSettings.MinFetchInterval, FeedsSettings.MaxFetchInterval);

        // Cleanup
        v.Range("Cleanup:ActiveUserDays", s.Cleanup.ActiveUserDays, 1, 3650);
        v.Range("Cleanup:TrashRetentionDays", s.Cleanup.TrashRetentionDays, 1, 3650);
        v.Range("Cleanup:AuditRetentionDays", s.Cleanup.AuditRetentionDays, 1, 36500);

        ValidateLiveTv(s.LiveTv, v);

        // Jobs
        if (!CronPlan.TryParse(s.Jobs.NightlyCron, out _, out var cronError))
            v.Add("Jobs:NightlyCron", cronError);
        v.Range("Jobs:RetentionDays", s.Jobs.RetentionDays, 1, 3650);

        // Backup
        v.Range("Backup:KeepCount", s.Backup.KeepCount, 1, 1000);
        v.Required("Backup:Path", s.Backup.Path);

        // Addons
        v.Range("Addons:StoreLimitMiB", s.Addons.StoreLimitMiB, AddonsSettings.MinStoreLimitMiB, AddonsSettings.MaxStoreLimitMiB);
        v.Range("Addons:MaxPackageMiB", s.Addons.MaxPackageMiB, AddonsSettings.MinPackageLimitMiB, AddonsSettings.MaxPackageLimitMiB);

        // Metrics, Smtp
        v.Networks("Metrics:AllowedNetworks", s.Metrics.AllowedNetworks);
        if (s.Smtp.Port is { } smtpPort)
            v.Range("Smtp:Port", smtpPort, 1, 65535);

        // Audit, Logging
        v.Range("Audit:RetentionDays", s.Audit.RetentionDays, 1, 36500);
        v.Range("Audit:IpTruncateDays", s.Audit.IpTruncateDays, 1, 36500);
        v.Range("Logging:RetentionDays", s.Logging.RetentionDays, 1, 3650);
        if (!Enum.TryParse<LogEventLevel>(s.Logging.MinimumLevel, ignoreCase: true, out _))
            v.Add("Logging:MinimumLevel", $"'{s.Logging.MinimumLevel}' is not a level (Verbose, Debug, Information, Warning, Error, Fatal).");
    }

    private static void ValidateLiveTv(LiveTvSettings live, Collector v)
    {
        v.Range("LiveTv:HorizonHours", live.HorizonHours, 6, 168);
        v.Range("LiveTv:MaxActiveChannels", live.MaxActiveChannels, 0, 64);
        v.Range("LiveTv:AheadSeconds", live.AheadSeconds, 6, 60);
        v.Range("LiveTv:LeadSeconds", live.LeadSeconds, 1, 30);
        v.Range("LiveTv:IdleSeconds", live.IdleSeconds, 10, 600);
        v.Range("LiveTv:SegmentSeconds", live.SegmentSeconds, 2, 10);
        v.Range("LiveTv:WindowSegments", live.WindowSegments, 3, 30);
        v.Range("LiveTv:KeepSegments", live.KeepSegments, 0, 30);
        v.Range("LiveTv:PreloadLeadSeconds", live.PreloadLeadSeconds, 3, 60);
        v.Range("LiveTv:PreloadTimeoutSeconds", live.PreloadTimeoutSeconds, 30, 600);
        if (!string.IsNullOrWhiteSpace(live.DefaultTimeZone) && CronPlan.ResolveZone(live.DefaultTimeZone, null, new List<string>()) is null)
            v.Add("LiveTv:DefaultTimeZone", $"unknown IANA time zone '{live.DefaultTimeZone}' (e.g. 'Europe/Berlin' or 'UTC').");
        if (live.Profiles.Count is < 1 or > LiveTvSettings.MaxProfiles)
            v.Add("LiveTv:Profiles", $"must have 1 to {LiveTvSettings.MaxProfiles} entries (has {live.Profiles.Count}).");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < live.Profiles.Count; i++)
        {
            var profile = live.Profiles[i];
            var name = $"LiveTv:Profiles:{i}";
            if (!IsProfileKey(profile.Key))
                v.Add($"{name}:Key", $"'{profile.Key}' must have 1 to {MaxProfileKeyLength} letters, digits, '-' or '_' and must not be '{ReservedProfileKey}'.");
            else if (!keys.Add(profile.Key))
                v.Add($"{name}:Key", $"'{profile.Key}' is used by another profile.");
            if (profile.Width <= 0)
                v.Add($"{name}:Width", $"must be greater than 0 (is {profile.Width}).");
            if (profile.Height <= 0)
                v.Add($"{name}:Height", $"must be greater than 0 (is {profile.Height}).");
            if (profile.Fps <= 0)
                v.Add($"{name}:Fps", $"must be greater than 0 (is {profile.Fps}).");
            if (profile.VideoBitrate <= 0)
                v.Add($"{name}:VideoBitrate", $"must be greater than 0 (is {profile.VideoBitrate}).");
        }
    }

    private const int MaxProfileKeyLength = 32;

    // The key is a path segment of the live stream URLs, next to the literal timeshift segment "shift".
    private const string ReservedProfileKey = "shift";

    private static bool IsProfileKey(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= MaxProfileKeyLength && value != ReservedProfileKey
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>Genau scheme://host[:port], ohne Pfad, Query und Benutzerangabe.</summary>
    private static bool IsOrigin(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && string.IsNullOrEmpty(uri.UserInfo)
        && string.Equals(value.TrimEnd('/'), uri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);

    /// <summary>"" oder "/a/b": nur ein Pfad, nie eine Origin (ARCHITECTURE §8).</summary>
    private static string? NormalizeBaseUrl(string? value, Collector v)
    {
        var trimmed = value?.Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(trimmed))
            return null;
        if (!trimmed.StartsWith('/') || trimmed.StartsWith("//", StringComparison.Ordinal)
            || trimmed.IndexOfAny(['?', '#', '\\', ' ']) >= 0
            || trimmed.Split('/').Any(segment => segment is "." or ".."))
        {
            v.Add("Http:BaseUrl", $"'{value}' must be a path like /snugshelf (no scheme, host, query or '..').");
            return value;
        }
        return trimmed;
    }

    private sealed class Collector(ICollection<string> errors)
    {
        public void Add(string key, string message) => errors.Add($"{key}: {message}");

        public void Range(string key, int value, int min, int max)
        {
            if (value < min || value > max)
                Add(key, $"must be between {min} and {max} (is {value}).");
        }

        public void Range(string key, TimeSpan value, TimeSpan min, TimeSpan max)
        {
            if (value < min || value > max)
                Add(key, $"must be between {min:c} and {max:c} (is {value:c}).");
        }

        public void Required(string key, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                Add(key, "must not be empty.");
        }

        public void Networks(string key, string? value)
        {
            foreach (var entry in SettingList.Split(value))
            {
                if (!SettingList.TryParseNetwork(entry, out _))
                    Add(key, $"'{entry}' is neither an IP address nor a network in CIDR notation (e.g. 10.0.0.0/8).");
            }
        }
    }
}
