using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;

namespace Snugshelf.Server.Localization;

/// <summary>
/// Server-localized problem <c>detail</c> (VIEWS.md 9.3, D173): the site text of a <see cref="ProblemText"/>, the default
/// text <c>problems.&lt;code&gt;</c> of a code, and the generic <c>problems.http</c> of a status without a code of its own.
/// </summary>
public interface ILocalizedProblems
{
    /// <summary>The default text of <paramref name="code"/> in <paramref name="language"/>, <c>null</c> when the code has none.</summary>
    string? Detail(string code, string language);

    /// <summary><paramref name="text"/> formatted in <paramref name="language"/>, <c>null</c> when its key has no text.</summary>
    string? Format(ProblemText text, string language);

    /// <summary>The generic text of a status (<c>problems.http</c>, for the codes <c>http.&lt;status&gt;</c>), <c>null</c> without it.</summary>
    string? Generic(int status, string language);
}

public sealed class LocalizedProblems(IServerTexts texts) : ILocalizedProblems
{
    private const string Prefix = "problems.";

    public string? Detail(string code, string language)
    {
        ArgumentNullException.ThrowIfNull(code);
        return Text(Prefix + code, language, arguments: null);
    }

    public string? Format(ProblemText text, string language)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Text(text.Key, language, text.Arguments);
    }

    public string? Generic(int status, string language) =>
        Text(TextKeys.ProblemHttp, language, new Dictionary<string, object?> { ["status"] = status });

    // The English text stands in for a language that lacks the key, in every environment: a missing text never fails a problem.
    private string? Text(string key, string language, IReadOnlyDictionary<string, object?>? arguments)
    {
        if (!texts.Contains(UiLanguages.Default, key))
            return null;
        var lang = LanguageCultures.Normalize(language);
        return texts.Format(texts.Contains(lang, key) ? lang : UiLanguages.Default, key, arguments);
    }
}
