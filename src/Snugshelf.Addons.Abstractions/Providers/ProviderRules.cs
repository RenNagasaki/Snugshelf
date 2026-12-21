namespace Snugshelf.Addons.Abstractions.Providers;

/// <summary>
/// The name rules of metadata and catalogue providers (contract 1.4.0, ADDONS.md 2.1). A provider id is short and not
/// prefixed with the addon id: it is the provider of external ids (<c>ExternalId.Provider</c>) and catalogue ids
/// (<c>&lt;providerId&gt;:&lt;key&gt;</c>), so it follows the catalogue id provider rule.
/// </summary>
public static class ProviderRules
{
    /// <summary>A provider id: 1 to 32 characters of <c>[a-z0-9.-]</c>, starting with a letter or digit.</summary>
    public const string IdPattern = "^[a-z0-9][a-z0-9.-]{0,31}$";

    /// <summary>A catalogue list key or a label key: 1 to 64 characters of <c>[a-z0-9.-]</c>, starting with a letter or digit.</summary>
    public const string KeyPattern = "^[a-z0-9][a-z0-9.-]{0,63}$";

    /// <summary>An episode ordering or image size name: 1 to 32 characters of <c>[a-z0-9-]</c>, starting with a letter or digit.</summary>
    public const string NamePattern = "^[a-z0-9][a-z0-9-]{0,31}$";

    /// <summary>A provider image key: 1 to 200 characters of <c>[A-Za-z0-9._~-]</c>, one path segment.</summary>
    public const string ImageKeyPattern = "^[A-Za-z0-9._~-]{1,200}$";

    /// <summary>The default rule of an external id value and a catalogue key: 1 to 200 characters of <c>[A-Za-z0-9._~:-]</c>.</summary>
    public const string ExternalIdPattern = "^[A-Za-z0-9._~:-]{1,200}$";

    /// <summary>The episode ordering of the core (the numbering of the files); never a provider id.</summary>
    public const string ReservedId = "file";

    public const int MaxIdLength = 32;

    public const int MaxKeyLength = 64;

    public const int MaxNameLength = 32;

    public const int MaxValueLength = 200;

    public static bool IsValidId(string? id) => Matches(id, MaxIdLength, allowDot: true);

    public static bool IsValidKey(string? key) => Matches(key, MaxKeyLength, allowDot: true);

    public static bool IsValidName(string? name) => Matches(name, MaxNameLength, allowDot: false);

    public static bool IsValidImageKey(string? key) => IsValue(key, "._~-");

    public static bool IsValidExternalId(string? value) => IsValue(value, "._~:-");

    private static bool Matches(string? value, int maxLength, bool allowDot)
    {
        if (string.IsNullOrEmpty(value) || value.Length > maxLength || !IsLowerOrDigit(value[0]))
            return false;
        foreach (var c in value)
        {
            if (!(IsLowerOrDigit(c) || c == '-' || (allowDot && c == '.')))
                return false;
        }
        return true;
    }

    private static bool IsValue(string? value, string extra)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxValueLength)
            return false;
        foreach (var c in value)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || extra.Contains(c, StringComparison.Ordinal)))
                return false;
        }
        return true;
    }

    private static bool IsLowerOrDigit(char c) => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c);
}
