namespace Snugshelf.Addons.Abstractions.Imports;

/// <summary>
/// The name rules and widths of import sources (contract 1.6.0, ADDONS.md 2.1). Every key a source returns is opaque to
/// the host and checked here wherever it is returned: one width per stored key (the narrowest table that stores it), no
/// control characters. An addon source is stored and addressed as type <c>&lt;addonId&gt;:&lt;name&gt;</c>.
/// </summary>
public static class ImportRules
{
    /// <summary>
    /// A source name: 1 to 32 characters of <c>[a-z0-9-]</c>, starting with a letter or digit (stricter than
    /// <see cref="AddonNames.LocalNamePattern"/>, so <c>&lt;addonId&gt;:&lt;name&gt;</c> fits <c>ImportSource.Type</c>).
    /// </summary>
    public const string SourceNamePattern = "^[a-z0-9][a-z0-9-]{0,31}$";

    /// <summary>An external id provider: 1 to 32 characters of <c>[a-z0-9.-]</c>, starting with a letter or digit.</summary>
    public const string ExternalIdProviderPattern = "^[a-z0-9][a-z0-9.-]{0,31}$";

    /// <summary>The local code of an <see cref="ImportSourceUnavailableException"/>; the host reports it as <c>&lt;addonId&gt;.&lt;code&gt;</c>.</summary>
    public const string FailureCodePattern = "^[a-z0-9][a-z0-9_.-]{0,63}$";

    public const int MaxSourceNameLength = 32;

    public const int MaxLibraryKeyLength = 256;

    /// <summary>The narrowest table that stores an account key is <c>Invitation.SourceAccountKey</c>.</summary>
    public const int MaxAccountKeyLength = 200;

    public const int MaxItemKeyLength = 512;

    public const int MaxPlayKeyLength = 512;

    public const int MaxSourceInstanceKeyLength = 256;

    public const int MaxExternalIdProviderLength = 32;

    public const int MaxExternalIdValueLength = 256;

    public const int MaxPlaylistImportKeyLength = 300;

    public const int MaxTitleLength = 500;

    public const int MaxFailureCodeLength = 64;

    /// <summary>The length of <see cref="ImportItem.Path"/> (contract 1.11.0); send no path rather than a cut one.</summary>
    public const int MaxPathLength = 1024;

    /// <summary>The length of an opaque value the host only hands back, such as a token or a PIN id (contract 1.11.0).</summary>
    public const int MaxOpaqueLength = 4096;

    /// <summary><see cref="ImportSourceInfo.Platform"/> of a server with <c>/</c> paths, case-sensitive (Linux, Synology).</summary>
    public const string Posix = "posix";

    /// <summary><see cref="ImportSourceInfo.Platform"/> of a server with <c>\</c> paths, drive or UNC, case-insensitive.</summary>
    public const string Windows = "windows";

    /// <summary><see cref="ImportSourceInfo.Platform"/> of a server with <c>/</c> paths, case-insensitive by default.</summary>
    public const string MacOs = "macos";

    public static IReadOnlyList<string> Platforms { get; } = [Posix, Windows, MacOs];

    public static bool IsValidSourceName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxSourceNameLength || !IsLowerOrDigit(name[0]))
            return false;
        foreach (var c in name)
        {
            if (!(IsLowerOrDigit(c) || c == '-'))
                return false;
        }
        return true;
    }

    public static bool IsValidLibraryKey(string? key) => IsKey(key, MaxLibraryKeyLength);

    public static bool IsValidAccountKey(string? key) => IsKey(key, MaxAccountKeyLength);

    public static bool IsValidItemKey(string? key) => IsKey(key, MaxItemKeyLength);

    public static bool IsValidPlayKey(string? key) => IsKey(key, MaxPlayKeyLength);

    public static bool IsValidSourceInstanceKey(string? key) => IsKey(key, MaxSourceInstanceKeyLength);

    public static bool IsValidPlaylistImportKey(string? key) => IsKey(key, MaxPlaylistImportKeyLength);

    public static bool IsValidExternalIdValue(string? value) => IsKey(value, MaxExternalIdValueLength);

    public static bool IsValidExternalIdProvider(string? provider)
    {
        if (string.IsNullOrEmpty(provider) || provider.Length > MaxExternalIdProviderLength || !IsLowerOrDigit(provider[0]))
            return false;
        foreach (var c in provider)
        {
            if (!(IsLowerOrDigit(c) || c is '.' or '-'))
                return false;
        }
        return true;
    }

    /// <summary>A title or name of at most <see cref="MaxTitleLength"/> characters.</summary>
    public static bool IsValidTitle(string? title) => title is not null && title.Length <= MaxTitleLength;

    public static bool IsValidFailureCode(string? code)
    {
        if (string.IsNullOrEmpty(code) || code.Length > MaxFailureCodeLength || !IsLowerOrDigit(code[0]))
            return false;
        foreach (var c in code)
        {
            if (!(IsLowerOrDigit(c) || c is '_' or '.' or '-'))
                return false;
        }
        return true;
    }

    public static bool IsPlatform(string? value) => value is Posix or Windows or MacOs;

    private static bool IsKey(string? key, int maxLength)
    {
        if (string.IsNullOrEmpty(key) || key.Length > maxLength)
            return false;
        foreach (var c in key)
        {
            if (char.IsControl(c))
                return false;
        }
        return true;
    }

    private static bool IsLowerOrDigit(char c) => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c);
}

/// <summary>The kinds of <see cref="ImportItem.Kind"/> and <see cref="ImportLibrary.Kind"/> (a library is <see cref="Movie"/> or <see cref="Show"/>).</summary>
public static class ImportItemKinds
{
    public const string Movie = "movie";

    public const string Show = "show";

    public const string Season = "season";

    public const string Episode = "episode";

    public static IReadOnlyList<string> All { get; } = [Movie, Show, Season, Episode];

    public static bool IsKnown(string? kind) => kind is Movie or Show or Season or Episode;

    public static bool IsLibraryKind(string? kind) => kind is Movie or Show;
}

/// <summary>The kinds of <see cref="ImportWatchlistEntry.Kind"/>.</summary>
public static class ImportWatchlistKinds
{
    public const string Movie = "movie";

    public const string Series = "series";

    public static bool IsKnown(string? kind) => kind is Movie or Series;
}
