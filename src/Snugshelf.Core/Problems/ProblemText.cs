namespace Snugshelf.Core.Problems;

/// <summary>
/// The server text of a problem site (D173, VIEWS.md 9.3): a site key <c>problems.&lt;code&gt;.&lt;variant&gt;</c> (or the
/// default <c>problems.&lt;code&gt;</c>) with its ICU arguments, formatted in the request language by the host. Keys are
/// complete string literals at the site; arguments are user-helpful values only (names, limits, allowed values, counts).
/// </summary>
public sealed record ProblemText(string Key, IReadOnlyDictionary<string, object?>? Arguments = null)
{
    public static ProblemText Of(string key, params (string Name, object? Value)[] arguments)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Length == 0)
            return new ProblemText(key);
        var values = new Dictionary<string, object?>(arguments.Length, StringComparer.Ordinal);
        foreach (var (name, value) in arguments)
            values.Add(name, value);
        return new ProblemText(key, values);
    }
}

/// <summary>
/// One failing form field of a 400 (VIEWS.md 4.5): <see cref="Name"/> is the JSON body path the form field uses (a
/// settings key as validated, relative, until the consumer prefixes it). The host writes <c>errors[Name]</c> from
/// <see cref="Text"/>, else the addon's translation of <see cref="AddonCode"/> (<c>&lt;addonId&gt;.&lt;code&gt;</c>), else
/// <see cref="Literal"/>.
/// </summary>
public sealed record ProblemField(string Name, ProblemText? Text = null, string? AddonCode = null, string? Literal = null);

/// <summary>A result that ends in an HTTP problem: status, code, the English <see cref="Message"/> (the <c>title</c>), and the server text and fields.</summary>
public interface IProblemOutcome
{
    int Status { get; }

    string? Code { get; }

    string? Message { get; }

    ProblemText? Text { get; }

    IReadOnlyList<ProblemField>? Fields { get; }
}
