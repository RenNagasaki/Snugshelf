namespace Snugshelf.Server.Views.Engine;

/// <summary>A matched route: the table entry and the parameter values of its pattern.</summary>
public sealed record ViewRouteMatch(IViewRoute Route, IReadOnlyDictionary<string, string> Values);

/// <summary>
/// Every registered <see cref="IViewRoute"/> (VIEWS.md 10: routes are validated against the route table). The most
/// specific pattern wins: more literal segments first, then a fixed length before a catch-all. Two routes with the same
/// shape (literals and parameter kinds equal) throw when the table is built.
/// </summary>
public sealed class ViewRouteTable
{
    private readonly IReadOnlyList<(ViewRoutePattern Pattern, IViewRoute Route)> _routes;

    public ViewRouteTable(IEnumerable<IViewRoute> routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        var entries = routes.Select(r => (Pattern: new ViewRoutePattern(r.Pattern), Route: r)).ToList();
        if (entries.GroupBy(e => e.Pattern.Shape, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new InvalidOperationException(
                $"View routes {string.Join(", ", twice.Select(e => e.Route.GetType().Name))} share the pattern shape '{twice.Key}'.");
        _routes = [.. entries.OrderByDescending(e => e.Pattern.LiteralCount).ThenBy(e => e.Pattern.HasCatchAll)];
    }

    public IEnumerable<string> Patterns => _routes.Select(r => r.Pattern.Text);

    public ViewRouteMatch? Match(RouteString route)
    {
        ArgumentNullException.ThrowIfNull(route);
        foreach (var (pattern, entry) in _routes)
        {
            if (pattern.Match(route.Segments) is { } values)
                return new ViewRouteMatch(entry, values);
        }

        return null;
    }
}
