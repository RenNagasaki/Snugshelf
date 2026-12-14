namespace Snugshelf.Addons.Abstractions.Http;

/// <summary>
/// The answer of an addon endpoint; build it through the static factories. The host translates it: JSON with its
/// serializer options, problem codes prefixed with the addon id (<c>&lt;addonId&gt;.&lt;code&gt;</c>).
/// </summary>
public abstract class AddonResult
{
    private protected AddonResult()
    {
    }

    /// <summary><paramref name="value"/> as JSON with <paramref name="statusCode"/>.</summary>
    public static AddonResult Json(object value, int statusCode = 200)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new AddonJsonResult(value, CheckStatus(statusCode));
    }

    /// <summary>A bare status code without a body.</summary>
    public static AddonResult Status(int statusCode) => new AddonStatusResult(CheckStatus(statusCode));

    /// <summary>204 without a body.</summary>
    public static AddonResult NoContent() => new AddonStatusResult(204);

    /// <summary>
    /// A problem with the local <paramref name="code"/> (for example <c>not_found</c>, no whitespace); the host answers
    /// <c>&lt;addonId&gt;.&lt;code&gt;</c> with <paramref name="statusCode"/> (400..599).
    /// </summary>
    public static AddonResult Problem(string code, int statusCode, string? detail = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        if (code.Any(char.IsWhiteSpace))
            throw new ArgumentException("A problem code contains no whitespace.", nameof(code));
        ArgumentOutOfRangeException.ThrowIfLessThan(statusCode, 400);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(statusCode, 599);
        return new AddonProblemResult(code, statusCode, detail);
    }

    /// <summary>Passes on a store write over a limit as the host's problem <c>addon.store_limit</c>.</summary>
    public static AddonResult StoreLimit() => new AddonStoreLimitResult();

    /// <summary>
    /// An image body with an <c>ETag</c> computed by the host from <paramref name="etagInputs"/> (ETag rule of D157 (6)):
    /// a request whose <c>If-None-Match</c> names it gets 304 and the stream is disposed unread.
    /// </summary>
    public static AddonResult Image(Stream content, string contentType, IEnumerable<string> etagInputs)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        ArgumentNullException.ThrowIfNull(etagInputs);
        var inputs = etagInputs.ToArray();
        if (inputs.Length == 0)
            throw new ArgumentException("An image result needs at least one ETag input.", nameof(etagInputs));
        if (inputs.Any(i => i is null))
            throw new ArgumentException("ETag inputs contain null.", nameof(etagInputs));
        return new AddonImageResult(content, contentType, inputs);
    }

    private static int CheckStatus(int statusCode)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(statusCode, 100);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(statusCode, 599);
        return statusCode;
    }
}

public sealed class AddonJsonResult : AddonResult
{
    internal AddonJsonResult(object value, int statusCode)
    {
        Value = value;
        StatusCode = statusCode;
    }

    public object Value { get; }

    public int StatusCode { get; }
}

public sealed class AddonStatusResult : AddonResult
{
    internal AddonStatusResult(int statusCode) => StatusCode = statusCode;

    public int StatusCode { get; }
}

public sealed class AddonProblemResult : AddonResult
{
    internal AddonProblemResult(string code, int statusCode, string? detail)
    {
        Code = code;
        StatusCode = statusCode;
        Detail = detail;
    }

    /// <summary>The local code, without the addon id.</summary>
    public string Code { get; }

    public int StatusCode { get; }

    public string? Detail { get; }
}

public sealed class AddonStoreLimitResult : AddonResult
{
    internal AddonStoreLimitResult()
    {
    }
}

public sealed class AddonImageResult : AddonResult
{
    internal AddonImageResult(Stream content, string contentType, IReadOnlyList<string> etagInputs)
    {
        Content = content;
        ContentType = contentType;
        EtagInputs = etagInputs;
    }

    public Stream Content { get; }

    public string ContentType { get; }

    public IReadOnlyList<string> EtagInputs { get; }
}
