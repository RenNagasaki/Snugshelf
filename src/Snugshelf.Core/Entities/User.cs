namespace Snugshelf.Core.Entities;

/// <summary>
/// Ein Konto (DATA_MODEL „Benutzerbezogen“). Felder der späteren Meilensteine (Altersfreigabe, Limits, Spurwahl)
/// kommen mit ihnen. <see cref="TokenGeneration"/> erhöht nur der zentrale Dienst im Host (ARCHITECTURE §7, D41, D45).
/// </summary>
/// <summary>Standardwerte neuer User.</summary>
public static class UserDefaults
{
    /// <summary>Kontingent der Behalten-Markierungen für Gäste (DELETION_RULES §Ausnahmen, D106 (9)).</summary>
    public const int GuestMaxKeepMarks = 20;
}

public sealed class User : Entity, IVersioned
{
    public const int MaxNameLength = 64;

    /// <summary>Anzeige- und Anmeldename, wie eingegeben (getrimmt).</summary>
    public required string Name { get; set; }

    /// <summary>
    /// <see cref="Name"/> ohne Groß- und Kleinschreibung (<see cref="NormalizeName"/>), eindeutig. Eigene Spalte statt
    /// einer Collation, damit beide Provider gleich vergleichen.
    /// </summary>
    public required string NameKey { get; set; }

    public string? Email { get; set; }

    /// <summary>Argon2id im PHC-Format (§11). Leer bei Systemusern, die sich nie anmelden.</summary>
    public string PasswordHash { get; set; } = string.Empty;

    public UserRole Role { get; set; }

    /// <summary>User language (<c>UiLanguages.Supported</c>), <c>null</c> = unset, see <c>UiLanguages.Effective</c> (D162).</summary>
    public string? Locale { get; set; }

    public bool IsGuest { get; set; }

    /// <summary>Höchste Altersfreigabe, die der User sieht (0/6/12/16/18), leer = unbegrenzt (M1, DATA_MODEL „Altersfreigabe“).</summary>
    public int? MaxAge { get; set; }

    /// <summary>Items ohne Freigabe, wirkt nur mit <see cref="MaxAge"/>.</summary>
    public UnratedPolicy UnratedPolicy { get; set; } = UnratedPolicy.Hide;

    /// <summary>Höchstzahl aktiver Sessions (D30), leer oder 0 = unbegrenzt, negativ nie gespeichert (D39).</summary>
    public int? MaxStreams { get; set; }

    /// <summary>Höchstzahl gleichzeitiger Transcodes (D30, D39).</summary>
    public int? MaxTranscodes { get; set; }

    /// <summary>Höchste Bitrate in bit/s für Remote-Clients (PLAYBACK „Limit“, D39).</summary>
    public long? MaxRemoteBitrate { get; set; }

    /// <summary>Höchstzahl aktiver Behalten-Markierungen ohne <c>Locked</c> (DELETION_RULES §Ausnahmen, D39), Gäste beim Anlegen 20 (D106 (9)).</summary>
    public int? MaxKeepMarks { get; set; }

    /// <summary>Spurwahl und Qualität als JSON (Schema M3 Welle 0b, D81), leer = Standard.</summary>
    public string? PlaybackPrefs { get; set; }

    /// <summary>
    /// Titelmusik für diesen User aus (D125, API <c>themeMusic</c> = nicht <see cref="ThemeMusicMuted"/>). Umgekehrt
    /// gespeichert, damit Bestand und neue Zeilen ohne DB-Standard <c>true</c> auskommen.
    /// </summary>
    public bool ThemeMusicMuted { get; set; }

    /// <summary>
    /// App-wide backdrop off for this user (D151, API <c>ambientBackdrop</c> = not <see cref="AmbientBackdropOff"/>). Stored
    /// inverted like <see cref="ThemeMusicMuted"/>, so existing and new rows need no DB default <c>true</c>.
    /// </summary>
    public bool AmbientBackdropOff { get; set; }

    /// <summary>Theme music in the user language first instead of the original language (D162).</summary>
    public bool ThemeOwnLanguage { get; set; }

    /// <summary>
    /// Own sidebar order as a JSON array of client-defined keys (D150), <c>null</c> = the client's default order.
    /// </summary>
    public string? SidebarOrder { get; set; }

    /// <summary>
    /// Own sections (shelves) as JSON (VIEWS.md 8.3 <c>settings/sections</c>), <c>null</c> = none; format and checks
    /// belong to the server views code.
    /// </summary>
    public string? Sections { get; set; }

    /// <summary>Home carousel shows a seeded random selection instead of the newest titles (D152, API <c>homeCarousel.mode</c>).</summary>
    public bool HomeCarouselRandom { get; set; }

    /// <summary>
    /// Libraries the random home carousel draws from (D152), at most <see cref="MaxHomeCarouselLibraries"/>, empty = the
    /// server default set. Ids of libraries the user no longer sees stay stored and are hidden on reading.
    /// </summary>
    public List<Guid> HomeCarouselLibraryIds { get; set; } = [];

    public const int MaxHomeCarouselLibraries = 50;

    /// <summary>File name of the own avatar below <c>{Paths:Config}/avatars</c> (D155), <c>null</c> = initials.</summary>
    public string? AvatarFile { get; set; }

    /// <summary>Notification switches as JSON <c>{ "off": [kinds] }</c> (D155), <c>null</c> = every kind on.</summary>
    public string? NotificationPrefs { get; set; }

    public const int MaxAvatarFileLength = 100;

    /// <summary>May create Live TV channels when <c>ServerSettings.LiveTvCreators</c> is <c>AdminsAndAllowed</c>.</summary>
    public bool CanCreateChannels { get; set; }

    /// <summary>
    /// May request titles in standard quality (D146). The column default is <c>false</c>: EF omits a <c>false</c> bool
    /// on insert when the DB default is <c>true</c>, so invite redemption sets it for non-guests instead.
    /// </summary>
    public bool CanRequest { get; set; }

    public bool CanRequest4K { get; set; }

    /// <summary>May choose the request target, profile, root folder and tags.</summary>
    public bool CanRequestAdvanced { get; set; }

    public bool AutoApprove { get; set; }

    public bool AutoApprove4K { get; set; }

    /// <summary>Movie requests per <see cref="MovieQuotaDays"/>; both or neither set, <c>null</c> = unlimited.</summary>
    public int? MovieQuotaLimit { get; set; }

    public int? MovieQuotaDays { get; set; }

    /// <summary>Requested seasons per <see cref="ShowQuotaDays"/>; both or neither set, <c>null</c> = unlimited.</summary>
    public int? ShowQuotaLimit { get; set; }

    public int? ShowQuotaDays { get; set; }

    /// <summary>Systemuser wie <c>deleted</c> (D37): nie anmeldbar, nie in <c>/users</c>.</summary>
    public bool IsSystem { get; set; }

    public bool Disabled { get; set; }

    public DateTimeOffset? DisabledAt { get; set; }

    public DateTimeOffset? LastLoginAt { get; set; }

    /// <summary>Über den Schreibpuffer, höchstens einmal je Stunde (M0 T10).</summary>
    public DateTimeOffset? LastActivityAt { get; set; }

    /// <summary>Steckt als <c>gen</c> in jedem Access-Token. Steigt sie, gilt kein altes Token mehr (D45).</summary>
    public long TokenGeneration { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// Last change of the visibility inputs (library access, <see cref="MaxAge"/>, <see cref="UnratedPolicy"/>,
    /// <see cref="Role"/>) or a restore (D157 (4)): a delta request whose walk started before it answers 410
    /// <c>sync.reset_required</c>. Set on insert by the context, on a change by the writer, for everyone by the restore follow-up.
    /// </summary>
    public DateTimeOffset AccessChangedAt { get; set; }

    public long Version { get; set; }

    /// <summary>Vergleichsform eines Namens: getrimmt, Unicode-Form C, Großbuchstaben (invariant).</summary>
    public static string NormalizeName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Trim().Normalize(System.Text.NormalizationForm.FormC).ToUpperInvariant();
    }
}

public enum UnratedPolicy
{
    Hide,
    Show,
}

public enum UserRole
{
    User,
    Admin,
}
