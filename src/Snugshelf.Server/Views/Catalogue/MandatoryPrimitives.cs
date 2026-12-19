namespace Snugshelf.Server.Views.Catalogue;

/// <summary>
/// The mandatory primitives of VIEWS.md 6.6, each in version 1: every catalogue reports them (else 400
/// <c>catalogue.primitives_missing</c>) and every fallback chain of the resolver ends in them. The one list for both.
/// </summary>
public static class MandatoryPrimitives
{
    public const int Version = 1;

    public static readonly IReadOnlyList<string> Types =
    [
        "stack", "scroll", "text", "image", "icon", "button", "list", "grid", "spacer", "divider", "badge", "progress",
        "textField", "toggle", "select", "multiSelect", "form", "handoff",
    ];

    /// <summary>The primitives <paramref name="catalogue"/> lacks in version 1, in table order.</summary>
    public static IReadOnlyList<string> MissingIn(ClientCatalogueDocument catalogue)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        return [.. Types.Where(type => !catalogue.HasBlock(type, Version))];
    }
}
