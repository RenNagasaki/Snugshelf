using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Server.Views.Routes.Items;

/// <summary>Forms of the item, playlist and sheet views.</summary>
public static class ItemForms
{
    /// <summary>A <c>form</c> with the label of its submit button (prop <c>submitLabel</c>), also its accessible name.</summary>
    public static Block Submit(Block form, string label)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        return form with { Props = (form.Props ?? ValueMap.Empty).With("submitLabel", label), A11y = new BlockA11y { Label = label } };
    }
}
