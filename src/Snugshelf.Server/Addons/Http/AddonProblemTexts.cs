using Snugshelf.Core.Metadata;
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
        var key = Prefix + code[(addon.Id.Length + 1)..];
        return addon.Texts.Contains(language, key) || addon.Texts.Contains(UiLanguages.Default, key) ? addon.Texts.Format(language, key) : null;
    }
}
