using System.Text.Json;

namespace Snugshelf.Addons.Abstractions.Feeds;

/// <summary>
/// The rules and widths of feed sources (contract 1.6.0, ADDONS.md 2.1 and 6.3), equal to the columns of
/// <c>FeedSource</c>, <c>FeedEntry</c> and <c>FeedEntryState</c>. The host checks every value a source returns with them;
/// a value outside them counts as a failed addon call.
/// </summary>
public static class FeedRules
{
    /// <summary>
    /// A feed source name: the rule of <see cref="Imports.ImportRules.SourceNamePattern"/> (1 to 32 characters of
    /// <c>[a-z0-9-]</c>, starting with a letter or digit), stricter than <see cref="AddonNames.LocalNamePattern"/>.
    /// </summary>
    public const string SourceNamePattern = Imports.ImportRules.SourceNamePattern;

    /// <summary>A source or entry external id: 1 to 200 characters of <c>[A-Za-z0-9._~:-]</c>.</summary>
    public const string ExternalIdPattern = "^[A-Za-z0-9._~:-]{1,200}$";

    /// <summary>The local code of <see cref="FeedResolution.Invalid"/>; the host reports it as <c>&lt;addonId&gt;.&lt;code&gt;</c>.</summary>
    public const string FailureCodePattern = "^[a-z0-9][a-z0-9_.-]{0,63}$";

    public const int MaxExternalIdLength = 200;

    public const int MaxTitleLength = 500;

    public const int MaxThumbnailUrlLength = 2048;

    public const int MaxFetchStateLength = 8000;

    public const int MaxEntriesPerFetch = 500;

    public const int MaxFailureCodeLength = 64;

    public static bool IsValidSourceName(string? name) => Imports.ImportRules.IsValidSourceName(name);

    public static bool IsValidExternalId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxExternalIdLength)
            return false;
        foreach (var c in id)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '~' or ':' or '-'))
                return false;
        }
        return true;
    }

    /// <summary>A title of 1 to <see cref="MaxTitleLength"/> characters.</summary>
    public static bool IsValidTitle(string? title) => !string.IsNullOrEmpty(title) && title.Length <= MaxTitleLength;

    /// <summary>An absolute <c>http</c> or <c>https</c> URL of at most <see cref="MaxThumbnailUrlLength"/> characters.</summary>
    public static bool IsValidThumbnailUrl(string? url) =>
        !string.IsNullOrEmpty(url) && url.Length <= MaxThumbnailUrlLength
        && Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>JSON of at most <see cref="MaxFetchStateLength"/> characters.</summary>
    public static bool IsValidFetchState(string? json) => json is not null && json.Length <= MaxFetchStateLength && IsJson(json, objectOnly: false);

    /// <summary>The engine parameters of a <see cref="FeedPlayTarget"/>: a JSON object.</summary>
    public static bool IsValidPlayParameters(string? json) => json is not null && IsJson(json, objectOnly: true);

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

    /// <summary>Why a resolution breaks the rules, <c>null</c> when it keeps them.</summary>
    public static string? Problem(FeedResolution resolution)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        return resolution.Status switch
        {
            FeedResolutionStatus.Found when !IsValidExternalId(resolution.ExternalId) => "external id outside the rule",
            FeedResolutionStatus.Found when !IsValidTitle(resolution.Title) => "title empty or longer than 500 characters",
            FeedResolutionStatus.Found when resolution.ThumbnailUrl is not null && !IsValidThumbnailUrl(resolution.ThumbnailUrl) => "thumbnail URL invalid",
            FeedResolutionStatus.Invalid when !IsValidFailureCode(resolution.Code) => "code outside the rule",
            _ => null,
        };
    }

    /// <summary>Why a fetch result breaks the rules, <c>null</c> when it keeps them.</summary>
    public static string? Problem(FeedFetchResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Title is not null && !IsValidTitle(result.Title))
            return "title empty or longer than 500 characters";
        if (result.ThumbnailUrl is not null && !IsValidThumbnailUrl(result.ThumbnailUrl))
            return "thumbnail URL invalid";
        if (result.FetchState is not null && !IsValidFetchState(result.FetchState))
            return "fetch state not JSON or longer than 8000 characters";
        if (result.Entries is null)
            return "entries missing";
        if (result.Entries.Count > MaxEntriesPerFetch)
            return "more than 500 entries";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in result.Entries)
        {
            if (entry is null || !IsValidExternalId(entry.ExternalId))
                return "entry external id outside the rule";
            if (!seen.Add(entry.ExternalId))
                return $"entry '{entry.ExternalId}' returned twice";
            if (!IsValidTitle(entry.Title))
                return $"entry '{entry.ExternalId}': title empty or longer than 500 characters";
            if (entry.ThumbnailUrl is not null && !IsValidThumbnailUrl(entry.ThumbnailUrl))
                return $"entry '{entry.ExternalId}': thumbnail URL invalid";
        }
        return null;
    }

    /// <summary>
    /// Why a play target breaks the rules, <c>null</c> when it keeps them. Whether the engine is one of the addon's
    /// <c>contributes.engines</c> the host checks per call.
    /// </summary>
    public static string? Problem(FeedPlayTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (string.IsNullOrWhiteSpace(target.Engine))
            return "engine missing";
        return IsValidPlayParameters(target.ParametersJson) ? null : "parameters not a JSON object";
    }

    private static bool IsJson(string json, bool objectOnly)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return !objectOnly || document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsLowerOrDigit(char c) => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c);
}
