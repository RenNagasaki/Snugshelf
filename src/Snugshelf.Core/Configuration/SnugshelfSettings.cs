namespace Snugshelf.Core.Configuration;

// Alle Einstellungen aus ARCHITECTURE §9 (D39), Schema `Bereich:Name`, als Env `SNUGSHELF__Bereich__Name`.
// Jede Einstellung kann auch als `…_FILE` kommen (Docker/Kubernetes-Secrets), das löst der Host auf.
// Listen (Netze, Origins) sind Texte mit Komma oder Semikolon als Trenner, damit sie als eine Env-Variable gehen.
// Die Standardwerte stehen hier und in der Tabelle, beide müssen übereinstimmen. Geprüft wird im Host beim Start.

/// <summary>Wurzel aller Einstellungen, ein Abschnitt je Bereich.</summary>
public sealed class SnugshelfSettings
{
    public HttpSettings Http { get; set; } = new();
    public DatabaseSettings Database { get; set; } = new();
    public PathsSettings Paths { get; set; } = new();
    public SetupSettings Setup { get; set; } = new();
    public AdminSettings Admin { get; set; } = new();
    public ServerSettings Server { get; set; } = new();
    public AuthSettings Auth { get; set; } = new();
    public PlaybackSettings Playback { get; set; } = new();
    public TranscodeSettings Transcode { get; set; } = new();
    public MetadataSettings Metadata { get; set; } = new();
    public LibrarySettings Library { get; set; } = new();
    public ImportSettings Import { get; set; } = new();
    public FeedsSettings Feeds { get; set; } = new();
    public CleanupSettings Cleanup { get; set; } = new();
    public LiveTvSettings LiveTv { get; set; } = new();
    public JobsSettings Jobs { get; set; } = new();
    public BackupSettings Backup { get; set; } = new();
    public MetricsSettings Metrics { get; set; } = new();
    public SmtpSettings Smtp { get; set; } = new();
    public AuditSettings Audit { get; set; } = new();
    public LoggingSettings Logging { get; set; } = new();
    public AddonsSettings Addons { get; set; } = new();
}

public sealed class HttpSettings
{
    public int Port { get; set; } = 8420;
    public string BindAddress { get; set; } = "0.0.0.0";
    public string? CertificatePath { get; set; }
    public string? CertificateKeyPath { get; set; }
    public string? CertificatePassword { get; set; }
    public string? CorsOrigins { get; set; }
    public string? TrustedProxies { get; set; }
    public string? LocalNetworks { get; set; }
    public string? BaseUrl { get; set; }
    public RateLimitSettings RateLimits { get; set; } = new();

    /// <summary>Eigenes TLS ist an, sobald ein Zertifikat konfiguriert ist (§11).</summary>
    public bool UsesTls => !string.IsNullOrWhiteSpace(CertificatePath);
}

/// <summary>
/// Grenzen der Rate-Limit-Policies je festem Fenster von einer Minute, <see cref="Report"/> je Stunde (D69, ARCHITECTURE
/// §11). Anheben ist für viele User hinter einer IP gedacht (NAT, Firmennetz, Neuanmeldung aller nach einem Restore).
/// </summary>
public sealed class RateLimitSettings
{
    /// <summary>Kleinster und größter erlaubter Wert je Policy.</summary>
    public const int MinPermitLimit = 1;
    public const int MaxPermitLimit = 1_000_000;

    public RateLimitPolicySettings Auth { get; set; } = new() { PermitLimit = 10 };
    public RateLimitPolicySettings Api { get; set; } = new() { PermitLimit = 300 };
    public RateLimitPolicySettings Media { get; set; } = new() { PermitLimit = 3000 };
    public RateLimitPolicySettings Hooks { get; set; } = new() { PermitLimit = 60 };
    public RateLimitPolicySettings Search { get; set; } = new() { PermitLimit = 120 };

    /// <summary>Reports of reviews and recommendation notes per user and hour (VIEWS.md 8.2).</summary>
    public RateLimitPolicySettings Report { get; set; } = new() { PermitLimit = 10 };

    /// <summary>Alle Policies mit dem Namen ihres Abschnitts, für Prüfung und Meldungen.</summary>
    public IEnumerable<(string Name, RateLimitPolicySettings Policy)> ByName() =>
        [(nameof(Auth), Auth), (nameof(Api), Api), (nameof(Media), Media), (nameof(Hooks), Hooks), (nameof(Search), Search), (nameof(Report), Report)];
}

public sealed class RateLimitPolicySettings
{
    public int PermitLimit { get; set; }
}

public sealed class DatabaseSettings
{
    public string Provider { get; set; } = "postgres";
    public string? ConnectionString { get; set; }
    public string SqlitePath { get; set; } = "/config/data/snugshelf.db";
    public bool AutoMigrate { get; set; } = true;
}

public sealed class PathsSettings
{
    public string Config { get; set; } = "/config";
    public string Cache { get; set; } = "/cache";
    public string Transcode { get; set; } = "/transcode";
}

public sealed class SetupSettings
{
    public string? Token { get; set; }
    public string? AdminUser { get; set; }
    public string? AdminPassword { get; set; }
}

public sealed class AdminSettings
{
    public string? AllowedNetworks { get; set; }
}

public sealed class ServerSettings
{
    /// <summary>IANA-Name. Leer heißt: aus <c>TZ</c>, sonst UTC.</summary>
    public string? TimeZone { get; set; }

    /// <summary>
    /// Whether an admin may restart the server through <c>POST /admin/restart</c> (ADDONS.md 10); the container's restart
    /// policy must bring it back (DEPLOYMENT).
    /// </summary>
    public bool AllowRestart { get; set; } = true;
}

public sealed class AuthSettings
{
    public int RefreshReuseSeconds { get; set; } = 30;
    public int RefreshDays { get; set; } = 90;
    public int InviteDays { get; set; } = 7;
    public int ResetHours { get; set; } = 24;
}

public sealed class PlaybackSettings
{
    public int ActiveStreamSeconds { get; set; } = 120;
    public int PausedActiveMinutes { get; set; } = 60;
    public int StreamIdleHours { get; set; } = 6;
    public int SessionRetentionDays { get; set; } = 90;
    /// <summary>Leer und 0 heißen unbegrenzt (D39).</summary>
    public int? ServerMaxTranscodes { get; set; }
    public int WatchedPercent { get; set; } = 90;
    public int ResumeMinSeconds { get; set; } = 120;
    /// <summary>Stillstands-Wächter der Player (Spike M3, D81): so lange ohne Fortschritt im Bild gilt als Fehler, über <c>/system/info</c>.</summary>
    public int StallSeconds { get; set; } = 10;
}

public sealed class TranscodeSettings
{
    /// <summary><c>none</c>, <c>nvenc</c>, <c>vaapi</c> oder <c>qsv</c>.</summary>
    public string Hardware { get; set; } = "none";
    public string VaapiDevice { get; set; } = "/dev/dri/renderD128";
    /// <summary>Leer heißt: höchstens 80 % des Dateisystems von <c>/transcode</c>.</summary>
    public double? MaxSizeGb { get; set; }
    /// <summary>Drossel: so viele Segmente läuft FFmpeg dem Abspielpunkt höchstens voraus (Spike M3, D81).</summary>
    public int SegmentsAhead { get; set; } = 5;
    /// <summary>Segmente hinter dem Abspielpunkt werden nach dieser Zeit gelöscht (Spike M3, D81).</summary>
    public int KeepBehindSeconds { get; set; } = 120;
}

public sealed class MetadataSettings
{
    public string? TmdbApiKey { get; set; }
}

public sealed class LibrarySettings
{
    public bool FileWatcher { get; set; } = true;
    public int MissingGraceDays { get; set; } = 7;
    public int MassLossPercent { get; set; } = 10;
    public int MassLossFiles { get; set; } = 50;
}

public sealed class ImportSettings
{
    public int ScanWaitHours { get; set; } = 6;

    /// <summary>Quelle vom Typ <c>test</c> sichtbar machen (nur E2E, D103). Standard aus, im Image nie gesetzt.</summary>
    public bool TestSource { get; set; }

    public PlexImportSettings Plex { get; set; } = new();
}

public sealed class PlexImportSettings
{
    public string? Token { get; set; }
}

/// <summary>Addon feed sources (contract 1.6.0): how often the host timer enqueues <c>feed-fetch</c>.</summary>
public sealed class FeedsSettings
{
    public static readonly TimeSpan MinFetchInterval = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan MaxFetchInterval = TimeSpan.FromHours(24);

    public TimeSpan FetchInterval { get; set; } = TimeSpan.FromHours(1);
}

public sealed class CleanupSettings
{
    public int ActiveUserDays { get; set; } = 90;
    public int TrashRetentionDays { get; set; } = 30;
    public int AuditRetentionDays { get; set; } = 365;
}

/// <summary>Live TV (LIVE_TV "Settings"): materialization, channel runs of live HLS and the preload of client stitching.</summary>
public sealed class LiveTvSettings
{
    public const int MaxProfiles = 8;

    public int HorizonHours { get; set; } = 48;

    /// <summary>0 = floor(cores / 2), at least 1.</summary>
    public int MaxActiveChannels { get; set; }

    public int AheadSeconds { get; set; } = 18;
    public int LeadSeconds { get; set; } = 3;
    public int IdleSeconds { get; set; } = 60;
    public int SegmentSeconds { get; set; } = 6;
    public int WindowSegments { get; set; } = 6;
    public int KeepSegments { get; set; } = 2;
    public int PreloadLeadSeconds { get; set; } = 10;
    public int PreloadTimeoutSeconds { get; set; } = 120;

    /// <summary>IANA id for new channels; empty = the zone of the server (<c>Server:TimeZone</c>, then <c>TZ</c>, then UTC).</summary>
    public string? DefaultTimeZone { get; set; }

    /// <summary>Output profiles of live HLS; audio is fixed at 48 kHz stereo AAC 160 kbit/s.</summary>
    public List<LiveTvProfile> Profiles { get; set; } =
    [
        new() { Key = "1080p", Width = 1920, Height = 1080, Fps = 25, VideoBitrate = 8_000_000 },
        new() { Key = "720p", Width = 1280, Height = 720, Fps = 25, VideoBitrate = 3_500_000 },
    ];

    public bool Loudnorm { get; set; } = true;
}

/// <summary>One live HLS output profile; <see cref="VideoBitrate"/> in bit/s.</summary>
public sealed class LiveTvProfile
{
    public string Key { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public int Fps { get; set; }
    public long VideoBitrate { get; set; }
}

public sealed class JobsSettings
{
    public string NightlyCron { get; set; } = "0 3 * * *";
    public int RetentionDays { get; set; } = 30;
}

public sealed class BackupSettings
{
    public int KeepCount { get; set; } = 14;
    public string Path { get; set; } = "/config/backups";
    public string? Passphrase { get; set; }
}

/// <summary>
/// Addon host settings (ADDONS.md 6.2). The addons' own settings live below <c>Addons:&lt;addonId&gt;:&lt;name&gt;</c> and are
/// read by the addon loader, not bound here.
/// </summary>
public sealed class AddonsSettings
{
    public const int MinStoreLimitMiB = 1;
    public const int MaxStoreLimitMiB = 1_048_576;

    public const int MinPackageLimitMiB = 1;
    public const int MaxPackageLimitMiB = 2048;

    /// <summary>Total size of one addon's store values in MiB (characters of the stored JSON).</summary>
    public int StoreLimitMiB { get; set; } = 512;

    /// <summary>Largest addon package file in MiB; the extracted content may be 4 times as large (ADDONS.md 7.3).</summary>
    public int MaxPackageMiB { get; set; } = 100;
}

public sealed class MetricsSettings
{
    public bool Enabled { get; set; }
    public string? Token { get; set; }
    public string? AllowedNetworks { get; set; }
}

public sealed class SmtpSettings
{
    public string? Host { get; set; }
    public int? Port { get; set; }
    public string? User { get; set; }
    public string? Password { get; set; }
    public string? From { get; set; }
}

public sealed class AuditSettings
{
    public int RetentionDays { get; set; } = 180;
    public int IpTruncateDays { get; set; } = 30;
}

public sealed class LoggingSettings
{
    public int RetentionDays { get; set; } = 14;
    /// <summary><c>Verbose</c>, <c>Debug</c>, <c>Information</c>, <c>Warning</c>, <c>Error</c> oder <c>Fatal</c>.</summary>
    public string MinimumLevel { get; set; } = "Information";
}
