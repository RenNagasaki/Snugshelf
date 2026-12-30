namespace Snugshelf.Addons.Abstractions.Http;

/// <summary>
/// The answer of an addon endpoint; build it through the static factories. The host translates it: JSON with its
/// serializer options, problem codes prefixed with the addon id (<c>&lt;addonId&gt;.&lt;code&gt;</c>). Only in an operation answered through
/// <see cref="Building.IFirstPartyBuilder.HandleLegacy"/> a code with a core text <c>problems.&lt;code&gt;</c> stays without the
/// prefix and uses that text.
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

    /// <summary>
    /// 201 with <paramref name="value"/> as JSON and a <c>Location</c> header that names the new resource (contract 1.10.0):
    /// <paramref name="path"/> on this server; the host adds the base path. The path is sent as given, so percent-encode
    /// everything outside ASCII.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="path"/> breaks the rule of <see cref="AddonServerPath"/>.</exception>
    public static AddonResult Created(string path, object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new AddonCreatedResult(AddonServerPath.Checked(path), value);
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
        CheckProblem(code, statusCode);
        return new AddonProblemResult(code, statusCode, detail);
    }

    /// <summary>
    /// A problem like <see cref="Problem(string, int, string?)"/> whose <c>detail</c> is a text in the request language
    /// (contract 1.8.0): <c>problems.&lt;code&gt;.&lt;variant&gt;</c>, or <c>problems.&lt;code&gt;</c> when <paramref name="variant"/> is
    /// <c>null</c> or has no text, formatted with the ICU <paramref name="arguments"/>. Without any text the problem has no
    /// <c>detail</c>. Never pass ids, paths or exception texts as arguments.
    /// </summary>
    /// <exception cref="ArgumentException">The code or the variant is empty or contains whitespace.</exception>
    public static AddonResult Problem(string code, int statusCode, string? variant, IReadOnlyDictionary<string, object?>? arguments)
    {
        CheckProblem(code, statusCode);
        CheckVariant(variant);
        return new AddonProblemResult(code, statusCode, null, variant, CopyArguments(arguments));
    }

    /// <summary>
    /// 302 to <paramref name="path"/> on this server (contract 1.8.0); the host adds the base path. The path may have a query
    /// and is sent as given, so percent-encode everything outside ASCII.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="path"/> breaks the rule of <see cref="AddonServerPath"/>.</exception>
    public static AddonResult Redirect(string path) => new AddonRedirectResult(AddonServerPath.Checked(path));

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

    internal static void CheckVariant(string? variant)
    {
        if (variant is not null && (variant.Length == 0 || variant.Any(char.IsWhiteSpace)))
            throw new ArgumentException("A text variant is not empty and contains no whitespace.", nameof(variant));
    }

    internal static IReadOnlyDictionary<string, object?>? CopyArguments(IReadOnlyDictionary<string, object?>? arguments) =>
        arguments is null ? null : new Dictionary<string, object?>(arguments, StringComparer.Ordinal);

    private static void CheckProblem(string code, int statusCode)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        if (code.Any(char.IsWhiteSpace))
            throw new ArgumentException("A problem code contains no whitespace.", nameof(code));
        ArgumentOutOfRangeException.ThrowIfLessThan(statusCode, 400);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(statusCode, 599);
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

/// <summary>A created resource with its path on this server (contract 1.10.0).</summary>
public sealed class AddonCreatedResult : AddonResult
{
    internal AddonCreatedResult(string path, object value)
    {
        Path = path;
        Value = value;
    }

    /// <summary>The checked path without the server's base path.</summary>
    public string Path { get; }

    public object Value { get; }
}

public sealed class AddonStatusResult : AddonResult
{
    internal AddonStatusResult(int statusCode) => StatusCode = statusCode;

    public int StatusCode { get; }
}

public sealed class AddonProblemResult : AddonResult
{
    internal AddonProblemResult(string code, int statusCode, string? detail, string? variant = null,
        IReadOnlyDictionary<string, object?>? arguments = null)
    {
        Code = code;
        StatusCode = statusCode;
        Detail = detail;
        Variant = variant;
        Arguments = arguments;
    }

    /// <summary>The local code, without the addon id.</summary>
    public string Code { get; }

    public int StatusCode { get; }

    public string? Detail { get; }

    /// <summary>The variant of the text <c>problems.&lt;code&gt;.&lt;variant&gt;</c>, <c>null</c> for the text of the code (contract 1.8.0).</summary>
    public string? Variant { get; }

    /// <summary>The ICU arguments of the text, <c>null</c> without any (contract 1.8.0).</summary>
    public IReadOnlyDictionary<string, object?>? Arguments { get; }
}

/// <summary>A redirect to a path of this server (contract 1.8.0).</summary>
public sealed class AddonRedirectResult : AddonResult
{
    internal AddonRedirectResult(string path) => Path = path;

    /// <summary>The checked path without the server's base path.</summary>
    public string Path { get; }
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
