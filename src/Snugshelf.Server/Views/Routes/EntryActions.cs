using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Views.Enrichment;

namespace Snugshelf.Server.Views.Routes;

/// <summary>
/// List templates bound to the per-entry actions of enriched models (<c>view.actions</c>, <c>Enrichment/CLAUDE.md</c>):
/// the URL at <c>view.actions.&lt;name&gt;.url</c>, body values at <c>view.actions.&lt;name&gt;.body.&lt;field&gt;</c>, operation
/// and method from <see cref="ModelActions.ByModel"/>. An entry without the action leaves the URL absent (VIEWS.md 4.3), so
/// the client does not offer the control for that entry.
/// </summary>
public static class EntryActions
{
    private const string Prefix = ModelView.Property + "." + ModelView.ActionsProperty + ".";

    public static Binding Url(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return PropValue.Bind(Prefix + name + ".url");
    }

    public static Binding Body(string name, string field)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        return PropValue.Bind(Prefix + name + ".body." + field);
    }

    /// <summary>
    /// The <c>call</c> of action <paramref name="name"/> of <paramref name="model"/>, with the body fields
    /// <paramref name="bodyFields"/> bound to the entry's action body.
    /// </summary>
    public static CallAction Call(string model, string name, CallThen? then = null, ActionConfirm? confirm = null, params IEnumerable<string> bodyFields)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        if (!ModelActions.ByModel.TryGetValue(model, out var actions) || !actions.TryGetValue(name, out var target))
            throw new ArgumentException($"{model} has no per-entry action '{name}'.", nameof(name));
        var fields = bodyFields.ToList();
        return new CallAction
        {
            Operation = target.Operation,
            Method = target.Method,
            Url = Url(name),
            Body = fields.Count == 0 ? null : new ValueMap(fields.Select(f => KeyValuePair.Create(f, (PropValue)Body(name, f)))),
            Then = then,
            Confirm = confirm,
        };
    }
}
