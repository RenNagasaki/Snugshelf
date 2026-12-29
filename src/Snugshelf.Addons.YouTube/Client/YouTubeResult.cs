using Snugshelf.Addons.Abstractions.Http;

namespace Snugshelf.Addons.YouTube;

/// <summary>
/// Outcome of a YouTube operation: a value, or an HTTP status with a code from <see cref="YouTubeErrors"/>.
/// <see cref="Variant"/> and <see cref="Arguments"/> pick and fill the text <c>problems.&lt;code&gt;.&lt;variant&gt;</c> of the
/// host; without a variant the text of the code applies.
/// </summary>
internal sealed record YouTubeResult<T>(T? Value, int Status, string? Code, string? Variant = null, IReadOnlyDictionary<string, object?>? Arguments = null)
{
    public bool IsOk => Code is null;

    public static YouTubeResult<T> Ok(T value) => new(value, 200, null);

    public static YouTubeResult<T> Fail(int status, string code, string? variant = null, params (string Name, object? Value)[] arguments) =>
        new(default, status, code, variant, arguments.Length == 0 ? null : arguments.ToDictionary(a => a.Name, a => a.Value, StringComparer.Ordinal));

    /// <summary>The same failure for another value type.</summary>
    public YouTubeResult<TOther> As<TOther>() => new(default, Status, Code, Variant, Arguments);

    /// <summary>The value as JSON, 204 for a <c>null</c> value, or the problem.</summary>
    public AddonResult ToAddonResult()
    {
        if (Code is not null)
            return AddonResult.Problem(Code, Status, Variant, Arguments);
        return Value is null ? AddonResult.NoContent() : AddonResult.Json(Value);
    }
}
