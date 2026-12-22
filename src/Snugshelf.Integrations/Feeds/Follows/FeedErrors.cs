using Snugshelf.Core.Catalogue;

namespace Snugshelf.Integrations.Feeds.Follows;

/// <summary>Problem codes of the feed follows, entries, states and play targets (decision 14); WebUI texts under <c>errors.&lt;code&gt;</c>.</summary>
public static class FeedErrors
{
    /// <summary>400: the follow input is empty, longer than 2048 characters or holds control characters, or the source refused it (<c>detail</c> = <c>&lt;addonId&gt;.&lt;code&gt;</c>).</summary>
    public const string InputInvalid = "feed.input_invalid";

    /// <summary>404: no source found a feed for the input, an unknown or foreign follow or entry, an unavailable entry or a gone play target.</summary>
    public const string NotFound = "feed.not_found";

    /// <summary>502: a feed source call failed (threw, ran past its time limit or returned a value outside the rules).</summary>
    public const string SourceFailed = "feed.source_failed";

    /// <summary>409: no available feed source serves the library's type, or the entry's addon is not available (ADDONS.md 9.2).</summary>
    public const string FeatureUnavailable = CatalogueErrors.FeatureUnavailable;

    public const string LibraryNotFound = "library.not_found";

    public const string RequestInvalid = "request.invalid";
}

/// <summary>Outcome of a feed operation: a value, or an HTTP status with a code from <see cref="FeedErrors"/>.</summary>
public sealed record FeedResult<T>(T? Value, int Status, string? Code, string? Message, string? Detail = null)
{
    public bool IsOk => Code is null;

    public static FeedResult<T> Ok(T value, int status = 200) => new(value, status, null, null);

    public static FeedResult<T> Fail(int status, string code, string message, string? detail = null) => new(default, status, code, message, detail);

    public FeedResult<TOther> As<TOther>() => new(default, Status, Code, Message, Detail);
}
