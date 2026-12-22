namespace Snugshelf.Addons.Abstractions.Services;

/// <summary>
/// The name rules and value sets of request backends and media managers (contract 1.5.0, ADDONS.md 2.1 and 6.3). A
/// service kind is the addon's own kind string of its service rows (<c>ExternalService.Kind</c>), not prefixed and not a
/// global name: two addons may register the same kind. Entry, file and quality keys are opaque to the host and checked by
/// <see cref="KeyPattern"/> wherever a point returns one.
/// </summary>
public static class ServiceRules
{
    /// <summary>A service kind: 1 to 32 characters of <c>[a-z0-9-]</c>, starting with a letter or digit.</summary>
    public const string KindPattern = "^[a-z0-9][a-z0-9-]{0,31}$";

    /// <summary>An entry, file or quality key: 1 to 200 characters of <c>[A-Za-z0-9._~:-]</c>.</summary>
    public const string KeyPattern = "^[A-Za-z0-9._~:-]{1,200}$";

    /// <summary>A media manager's action kind: 1 to 32 characters of <c>[a-z0-9-]</c>, starting with a letter or digit.</summary>
    public const string ActionKindPattern = "^[a-z0-9][a-z0-9-]{0,31}$";

    /// <summary>The audit detail name of a manager action kind, e.g. <c>Movie</c> or <c>Episode</c>.</summary>
    public const string AuditDetailNamePattern = "^[A-Za-z][A-Za-z0-9]{0,31}$";

    /// <summary>A request backend's local failure code; the host stores it as <c>&lt;addonId&gt;.&lt;code&gt;</c>.</summary>
    public const string FailureCodePattern = "^[a-z0-9][a-z0-9_.-]{0,63}$";

    public const int MaxKindLength = 32;

    public const int MaxKeyLength = 200;

    public const int MaxActionKindLength = 32;

    public const int MaxFailureCodeLength = 64;

    /// <summary>Content kind of a movie title.</summary>
    public const string Movie = "movie";

    /// <summary>Content kind of a series title.</summary>
    public const string Series = "series";

    /// <summary>Quality of a target or holding below UHD.</summary>
    public const string Standard = "standard";

    /// <summary>Quality of a UHD (4K) target or holding.</summary>
    public const string Uhd = "uhd";

    /// <summary>The point of a service row that takes requests (<see cref="Requests.IRequestBackend"/>).</summary>
    public const string RequestBackend = "request-backend";

    /// <summary>The point of a service row that owns library files (<see cref="Managers.IMediaManager"/>).</summary>
    public const string MediaManager = "media-manager";

    public static bool IsValidKind(string? kind) => IsName(kind, MaxKindLength);

    public static bool IsValidActionKind(string? kind) => IsName(kind, MaxActionKindLength);

    public static bool IsValidAuditDetailName(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= 32 && char.IsAsciiLetter(name[0]) && name.All(char.IsAsciiLetterOrDigit);

    public static bool IsValidKey(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > MaxKeyLength)
            return false;
        foreach (var c in key)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '~' or ':' or '-'))
                return false;
        }
        return true;
    }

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

    public static bool IsContentKind(string? value) => value is Movie or Series;

    public static bool IsQuality(string? value) => value is Standard or Uhd;

    public static bool IsPoint(string? value) => value is RequestBackend or MediaManager;

    private static bool IsName(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length > maxLength || !IsLowerOrDigit(value[0]))
            return false;
        foreach (var c in value)
        {
            if (!(IsLowerOrDigit(c) || c == '-'))
                return false;
        }
        return true;
    }

    private static bool IsLowerOrDigit(char c) => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c);
}
