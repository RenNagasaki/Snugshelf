using Snugshelf.Core.Metadata;

namespace Snugshelf.Server.Localization;

/// <summary>
/// Server-localized problem <c>detail</c> (VIEWS.md 9.3) for the codes that have a text under <c>problems.&lt;code&gt;</c>
/// (so far the <c>view.*</c>, <c>catalogue.*</c> and <c>social.*</c> codes of M8). Other codes keep their English detail.
/// </summary>
public interface ILocalizedProblems
{
    /// <summary>The detail text of <paramref name="code"/> in <paramref name="language"/>, <c>null</c> when the code has none.</summary>
    string? Detail(string code, string language);
}

public sealed class LocalizedProblems(IServerTexts texts) : ILocalizedProblems
{
    private const string Prefix = "problems.";

    public string? Detail(string code, string language)
    {
        ArgumentNullException.ThrowIfNull(code);
        var key = Prefix + code;
        return texts.Contains(UiLanguages.Default, key) ? texts.Format(language, key) : null;
    }
}
