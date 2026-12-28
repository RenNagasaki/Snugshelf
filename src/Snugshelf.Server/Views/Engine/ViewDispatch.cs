using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Options;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Http;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Views.Engine;

/// <summary>
/// The one dispatch of view contributions (D168 (2), (5)): builds the contract request of every contribution, built-in
/// or addon (the typed host request attached through <see cref="HostViewRequests"/>), calls it through
/// <see cref="ContractViews.InvokeAsync"/>, marks addon content with its owner for the URL guard and places slot
/// sections. Built-in documents and sections pass through unchanged (same objects, so their annotations stay), and so
/// does a host-built section an addon returns (<see cref="ViewAnnotation.HostBuilt"/>); an addon document gets the
/// request's format, route and language. A failing addon document throws
/// <see cref="AddonViewFailedException"/> (500 with the addon id); a failing or late slot section is left out.
/// </summary>
public sealed class ViewDispatch(ContractViews views, IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json)
{
    /// <summary>The item slots in document order.</summary>
    public static IReadOnlyList<string> ItemSlots { get; } =
        [ViewSlots.ItemAfterHeader, ViewSlots.ItemAfterActions, ViewSlots.ItemAfterChildren, ViewSlots.ItemEnd];

    private static readonly string[] HeaderAnchors = ["header"];
    private static readonly string[] ActionAnchors = ["actions"];
    private static readonly string[] ChildrenAnchors = ["children", "seasons", "episodes"];

    public ContractViews Views => views;

    /// <summary>The contract request for one contribution, with <paramref name="host"/> attached for built-in contributions.</summary>
    public AddonViewRequest Request(ViewRequest view, object host, string? slot = null, JsonObject? item = null, JsonObject? library = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        var request = new AddonViewRequest
        {
            Viewer = new AddonViewer(view.UserId, view.IsAdmin),
            AdminView = view.Context.AdminCapable,
            Language = view.Language,
            Format = view.Format,
            Route = view.Route.Value,
            Values = view.Values,
            Query = view.Query.ToDictionary(q => q.Key, q => (IReadOnlyList<string>)[.. q.Value.OfType<string>()], StringComparer.Ordinal),
            Slot = slot,
            Item = item,
            Library = library,
        };
        return HostViewRequests.Attach(request, host);
    }

    /// <summary>
    /// The item view request the dispatch attached to <paramref name="request"/>, <c>null</c> for a request of another view
    /// or one the host did not build (a copy an addon made included).
    /// </summary>
    internal static ItemViewRequest? ItemOf(AddonViewRequest request) => HostViewRequests.Find<ItemViewRequest>(request);

    /// <summary>A value as the host's JSON answers it (the <c>getItem</c>/<c>getLibrary</c> body an addon reads).</summary>
    public JsonObject Json<T>(T value) => JsonSerializer.SerializeToNode(value, json.Value.SerializerOptions)!.AsObject();

    /// <summary>The document of <paramref name="contribution"/>; an addon's marked with its owner.</summary>
    /// <exception cref="AddonViewFailedException">The addon threw or took longer than <see cref="ContractViews.Timeout"/>.</exception>
    public async Task<ViewDocument?> DocumentAsync(ViewContribution contribution, AddonViewRequest request, ViewRequest view, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        ArgumentNullException.ThrowIfNull(view);
        var result = await views.InvokeAsync(contribution, (c, token) => c.BuildAsync(request, token), cancellationToken).ConfigureAwait(false);
        if (result.Failed)
            throw new AddonViewFailedException(contribution.AddonId!);
        if (contribution.AddonId is not { } addonId || result.Value is not { } document)
            return result.Value;
        return Owned(document with { Format = view.Format, Route = view.Route.Value, Lang = view.Language }, addonId);
    }

    /// <summary>One section of <paramref name="contribution"/>'s document; an addon's marked with its owner.</summary>
    /// <exception cref="AddonViewFailedException">The addon threw or took longer than <see cref="ContractViews.Timeout"/>.</exception>
    public async Task<ViewSection?> SectionAsync(ViewContribution contribution, AddonViewRequest request, string sectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        var result = await views.InvokeAsync(contribution, (c, token) => c.BuildSectionAsync(request, sectionId, token), cancellationToken).ConfigureAwait(false);
        if (result.Failed)
            throw new AddonViewFailedException(contribution.AddonId!);
        return contribution.AddonId is { } addonId && result.Value is { } section ? Owned(section, addonId) : result.Value;
    }

    /// <summary>
    /// The sections addons add to <paramref name="slot"/> of <paramref name="view"/>, in slot order, each with the id
    /// <c>&lt;addonId&gt;:&lt;name&gt;</c>; a contribution that answers <c>null</c>, throws or is late is left out.
    /// </summary>
    public async Task<IReadOnlyList<ViewSection>> SlotAsync(ViewRequest view, string slot, object host, JsonObject? item, CancellationToken cancellationToken,
        string? only = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        var addons = await view.Addons.GetAsync(cancellationToken).ConfigureAwait(false);
        var sections = new List<ViewSection>();
        foreach (var (name, contribution) in views.SlotSections(slot, addons))
        {
            var id = SlotSectionId(contribution.AddonId!, name);
            if (only is not null && only != id)
                continue;
            var request = Request(view, host, slot, item);
            var result = await views.InvokeAsync(contribution, (c, token) => c.BuildSectionAsync(request, name, token), cancellationToken).ConfigureAwait(false);
            if (result is { Failed: false, Value: { } section })
            {
                var owned = Owned(section, contribution.AddonId!);
                sections.Add(ViewAnnotations.CopyFrom(owned with { Id = id }, owned));
            }
        }
        return sections;
    }

    public static string SlotSectionId(string addonId, string name) => addonId + ":" + name;

    /// <summary>
    /// <paramref name="document"/> with the item slot sections placed: <c>after-header</c> behind <c>header</c>,
    /// <c>after-actions</c> behind <c>actions</c>, <c>after-children</c> behind the children list (<c>children</c>,
    /// <c>seasons</c> or <c>episodes</c>), each falling back to the slot before it (the first to the top), <c>end</c> last.
    /// </summary>
    public static ViewDocument PlaceItemSlots(ViewDocument document, IReadOnlyDictionary<string, IReadOnlyList<ViewSection>> slots)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(slots);
        if (slots.Values.All(s => s.Count == 0))
            return document;
        var original = document.Sections;
        int After(string[] anchors, int fallback)
        {
            var last = -1;
            for (var i = 0; i < original.Count; i++)
            {
                if (anchors.Contains(original[i].Id, StringComparer.Ordinal))
                    last = i;
            }
            return last < 0 ? fallback : last + 1;
        }
        var header = After(HeaderAnchors, 0);
        var actions = Math.Max(After(ActionAnchors, header), header);
        var children = Math.Max(After(ChildrenAnchors, actions), actions);
        var positions = new (int Position, string Slot)[]
        {
            (header, ViewSlots.ItemAfterHeader), (actions, ViewSlots.ItemAfterActions), (children, ViewSlots.ItemAfterChildren), (original.Count, ViewSlots.ItemEnd),
        };
        var placed = new List<ViewSection>();
        for (var i = 0; i <= original.Count; i++)
        {
            foreach (var (position, slot) in positions)
            {
                if (position == i && slots.TryGetValue(slot, out var added))
                    placed.AddRange(added);
            }
            if (i < original.Count)
                placed.Add(original[i]);
        }
        return document with { Sections = placed };
    }

    /// <summary>
    /// Every section and toolbar block of an addon document marked as content of <paramref name="addonId"/>, except the
    /// sections the host built for it: they stay the same objects with the host's marks.
    /// </summary>
    public static ViewDocument Owned(ViewDocument document, string addonId)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document with
        {
            Sections = [.. document.Sections.Select(s => Owned(s, addonId))],
            Toolbar = [.. document.Toolbar.Select(b => ViewAnnotations.WithoutHostMarks(b).OwnedBy(addonId))],
        };
    }

    private static ViewSection Owned(ViewSection section, string addonId)
    {
        if (ViewAnnotations.Of(section)?.HostBuilt == true)
            return section;
        var block = ViewAnnotations.WithoutHostMarks(section.Block);
        var empty = section.Empty is null ? null : ViewAnnotations.WithoutHostMarks(section.Empty);
        var own = ReferenceEquals(block, section.Block) && ReferenceEquals(empty, section.Empty) ? section : section with { Block = block, Empty = empty };
        return own.OwnedBy(addonId);
    }

    /// <summary>Every section of <paramref name="document"/> also stale on <c>addons-changed</c> (a view that carries or may carry addon content).</summary>
    public static ViewDocument StaleOnAddons(ViewDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document with { Sections = [.. document.Sections.Select(StaleOnAddons)] };
    }

    public static ViewSection StaleOnAddons(ViewSection section)
    {
        ArgumentNullException.ThrowIfNull(section);
        var staleOn = section.StaleOn ?? [];
        return staleOn.Contains(ClientEventTypes.AddonsChanged, StringComparer.Ordinal)
            ? section
            : ViewAnnotations.CopyFrom(section with { StaleOn = [.. staleOn, ClientEventTypes.AddonsChanged] }, section);
    }
}

/// <summary>An addon's view document (route, item, library or tab) failed or was late: 500 <c>server.internal_error</c> with the addon id.</summary>
public sealed class AddonViewFailedException(string addonId) : Exception($"The view contribution of addon {addonId} failed.")
{
    public string AddonId { get; } = addonId;
}

/// <summary>Answers <see cref="AddonViewFailedException"/> with 500 <c>server.internal_error</c> and the addon id in <c>addonId</c> (D168 (5)).</summary>
public sealed class AddonViewFailedExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (exception is not AddonViewFailedException failure)
            return false;
        await ApiProblem.Create(StatusCodes.Status500InternalServerError, ProblemCodes.InternalError, "An addon view failed.",
            text: ProblemText.Of("problems.server.internal_error.addons_view_failed"), extensions: AddonErrors.Concerning(failure.AddonId))
            .ExecuteAsync(httpContext).ConfigureAwait(false);
        return true;
    }
}
