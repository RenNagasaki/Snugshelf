using Snugshelf.Core.Metadata;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.Server.Addons.Http;

/// <summary>
/// The <c>detail</c> of an addon problem answered without one (ADDONS.md 5.5, VIEWS.md 9.3): the code is
/// <c>&lt;addonId&gt;.&lt;code&gt;</c>, the text the addon's <c>problems.&lt;code&gt;</c> in the request language, else in
/// <c>en</c>; without either there is no detail.
/// </summary>
public static class AddonProblemTexts
{
    public const string Prefix = "problems.";

    public static string? Detail(AddonRegistry registry, string code, string language)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(code);
        var addon = registry.Addons.Where(a => code.Length > a.Id.Length + 1 && code.StartsWith(a.Id + ".", StringComparison.Ordinal))
            .MaxBy(a => a.Id.Length);
        if (addon is null)
            return null;
        return Format(addon.Texts, code[(addon.Id.Length + 1)..], variant: null, arguments: null, language);
    }

    /// <summary>
    /// The text of the local <paramref name="code"/>: <c>problems.&lt;code&gt;.&lt;variant&gt;</c>, else
    /// <c>problems.&lt;code&gt;</c>, with <paramref name="arguments"/>; <c>null</c> without either.
    /// </summary>
    public static string? Format(AddonTexts texts, string code, string? variant, IReadOnlyDictionary<string, object?>? arguments, string language)
    {
        ArgumentNullException.ThrowIfNull(texts);
        ArgumentNullException.ThrowIfNull(code);
        bool Has(string text) => texts.Contains(language, text) || texts.Contains(UiLanguages.Default, text);
        var name = Prefix + code;
        if (variant is not null && Has(name + "." + variant))
            name += "." + variant;
        return Has(name) ? texts.Format(language, name, arguments) : null;
    }
}
