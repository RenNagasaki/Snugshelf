using System.Text;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Views.Catalogue;

namespace Snugshelf.Server.Views.Resolution;

/// <summary>
/// Resolves a built view document for one client (VIEWS.md 6.4): only reported block versions, actions and engines,
/// fallbacks resolved until every node is a reported pair, icons, admin and store marks applied, section data passed
/// through <see cref="IDocumentDataTransform"/>, and the size limits of VIEWS.md 4.1. Pure: the input is never changed.
/// </summary>
public static class ViewResolver
{
    public const int MaxSections = 40;
    public const int MaxInlineEntries = 60;
    public const int MaxDocumentBytes = 512 * 1024;

    private const int MaxFallbackDepth = 8;

    public static ViewDocument Resolve(ViewDocument document, ResolveContext context, IDocumentDataTransform transform) =>
        Resolve(document, context, transform, BlockCatalogueV1.Catalogue);

    internal static ViewDocument Resolve(ViewDocument document, ResolveContext context, IDocumentDataTransform transform, BlockCatalogue catalogue)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(transform);
        ArgumentNullException.ThrowIfNull(catalogue);

        var run = new Run(context, catalogue, transform);
        var sections = new List<ViewSection>();
        foreach (var section in document.Sections)
        {
            if (sections.Count == MaxSections)
                break;
            if (run.Section(section) is { } resolved)
                sections.Add(resolved);
        }

        var resolvedDocument = document with { Sections = sections, Toolbar = run.Blocks(document.Toolbar, inTemplate: false) };
        return FitSize(resolvedDocument);
    }

    /// <summary>Cuts inline entries from the last section backwards until the document is within <see cref="MaxDocumentBytes"/>; never removes a section.</summary>
    private static ViewDocument FitSize(ViewDocument document)
    {
        var size = Size(document);
        if (size <= MaxDocumentBytes)
            return document;

        var sections = document.Sections.ToList();
        var index = sections.Count - 1;
        while (size > MaxDocumentBytes && index >= 0)
        {
            var section = sections[index];
            if (section.Data is not { Source: not null } data || !HasEntries(data))
            {
                index--;
                continue;
            }

            var cut = data.Items is { } items ? data with { Items = Take(items, Keep(items, size - MaxDocumentBytes)) } : WithoutItem(data);
            sections[index] = ViewAnnotations.CopyFrom(section with { Data = cut with { Source = data.Source with { Next = null } } }, section);
            size = Size(document with { Sections = sections });
        }

        return document with { Sections = sections };
    }

    /// <summary>How many leading entries stay when about <paramref name="excess"/> bytes have to go.</summary>
    private static int Keep(JsonArray items, long excess)
    {
        var keep = items.Count;
        long removed = 0;
        while (keep > 0 && removed < excess)
        {
            keep--;
            removed += Encoding.UTF8.GetByteCount(items[keep]?.ToJsonString(ViewJson.Options) ?? "null") + 1;
        }

        return keep;
    }

    private static SectionData WithoutItem(SectionData data) =>
        new() { Model = data.Model, Source = data.Source };

    private static long Size(ViewDocument document) => Encoding.UTF8.GetByteCount(ViewJson.Serialize(document));

    private static bool HasEntries(SectionData data) => data.Items is { Count: > 0 } || data.Item is not null;

    private static JsonArray Take(JsonArray items, int count) => new([.. items.Take(count).Select(n => n?.DeepClone())]);

    private sealed class Run(ResolveContext context, BlockCatalogue catalogue, IDocumentDataTransform transform)
    {
        public ViewSection? Section(ViewSection section)
        {
            if (Hidden(section))
                return null;
            if (Block(section.Block, inTemplate: false, depth: 0) is not { } block)
                return null;
            var empty = section.Empty is null ? null : Block(section.Empty, inTemplate: false, depth: 0);

            var data = section.Data;
            if (data is not null)
            {
                data = Limit(transform.Apply(data, context));
                if (!HasEntries(data) && empty is null)
                    return null;
            }

            return ViewAnnotations.CopyFrom(section with { Block = block, Empty = empty, Data = data }, section);
        }

        public IReadOnlyList<Block> Blocks(IReadOnlyList<Block> blocks, bool inTemplate)
        {
            var resolved = new List<Block>(blocks.Count);
            foreach (var block in blocks)
            {
                if (Block(block, inTemplate, depth: 0) is { } kept)
                    resolved.Add(kept);
            }

            return resolved;
        }

        private static SectionData Limit(SectionData data)
        {
            if (data.Items is not { Count: > MaxInlineEntries } items)
                return data;
            return data with
            {
                Items = Take(items, MaxInlineEntries),
                Source = data.Source is null ? null : data.Source with { Next = null },
            };
        }

        private Block? Block(Block block, bool inTemplate, int depth)
        {
            if (Hidden(block))
                return null;

            var annotation = ViewAnnotations.Of(block);
            if (!context.WebEngine && annotation?.RequiresBrowser is { } page)
            {
                if (block.Action is null)
                    return Block(HandoffBlock(page, LabelOf(block)), inTemplate, depth + 1);
                block = ViewAnnotations.CopyFrom(block with { Action = Handoff(page, block) }, block);
            }

            var definition = catalogue.Find(block.Type);
            var version = Version(block, definition);
            if (version is null)
            {
                if (definition?.Fallback is null)
                    return null;
                if (depth >= MaxFallbackDepth)
                    throw new InvalidOperationException($"The fallback chain of '{block.Type}' does not end in a mandatory primitive.");
                return Block(ViewAnnotations.CopyFrom(definition.Fallback(block), block), inTemplate, depth + 1);
            }

            var action = block.Action;
            if (action is not null)
            {
                action = Action(action, block, inTemplate);
                if (action is null && block.Type == "button")
                    return null;
            }

            var children = block.Children is null ? null : Blocks(block.Children, inTemplate);
            var item = block.Item is null ? null : Block(block.Item, inTemplate: true, depth: 0);
            if (definition?.Container == true
                && (block.Children is { Count: > 0 } || block.Item is not null)
                && children is not { Count: > 0 } && item is null)
            {
                return null;
            }

            var resolved = block with { V = version.Value, Props = Props(block.Props, definition), Action = action, Children = children, Item = item };
            if (resolved.Type == "icon" && !IconAllowed(resolved.Props?.GetValueOrDefault("name")?.AsString()))
            {
                if (resolved.Props?.GetValueOrDefault("label")?.AsString() is not { Length: > 0 } label)
                    return null;
                resolved = new Block { Type = "text", V = MandatoryPrimitives.Version, Props = ValueMap.Of(("text", label)), Action = action, A11y = resolved.A11y };
            }

            return ViewAnnotations.CopyFrom(resolved, block);
        }

        /// <summary>The highest version both sides have; for a type outside the server catalogue the reported version as sent.</summary>
        private int? Version(Block block, BlockDefinition? definition)
        {
            if (definition is null)
                return context.HasBlock(block.Type, block.V) ? block.V : null;
            for (var i = definition.Versions.Count - 1; i >= 0; i--)
            {
                if (context.HasBlock(block.Type, definition.Versions[i]))
                    return definition.Versions[i];
            }

            return null;
        }

        private ValueMap? Props(ValueMap? props, BlockDefinition? definition)
        {
            if (props is null)
                return null;
            var kept = props.Where(p => Keep(p.Key, p.Value, definition)).ToList();
            return kept.Count == props.Count ? props : new ValueMap(kept);
        }

        private bool Keep(string name, PropValue value, BlockDefinition? definition) =>
            value switch
            {
                Binding => definition?.Bindable.Contains(name) == true,
                _ when name == "icon" => IconAllowed(value.AsString()),
                _ => true,
            };

        private bool IconAllowed(string? name) => ViewIcons.Contains(name) && context.HasIcon(name!);

        /// <summary>The action the client may run, its replacement, or <c>null</c> when it has to go.</summary>
        private ViewAction? Action(ViewAction action, Block owner, bool inTemplate)
        {
            if (Hidden(action) || (!inTemplate && HasBinding(action)))
                return null;
            if (!context.WebEngine && ViewAnnotations.Of(action)?.RequiresBrowser is { } page)
                return Handoff(page, owner);

            switch (action)
            {
                case EngineAction engine:
                    return Engine(engine, owner, inTemplate);
                case OpenUrlAction open when !context.WebEngine:
                    return Handoff(open.Url, owner);
                case ToggleAction toggle when Hidden(toggle.On) || Hidden(toggle.Off):
                    return null;
                default:
                    return action;
            }
        }

        private ViewAction? Engine(EngineAction action, Block owner, bool inTemplate)
        {
            var engine = ViewEngines.Find(action.Engine);
            var needsWebEngine = engine?.NeedsWebEngine == true;
            if (context.HasEngine(action.Engine, engine?.Version ?? 1, []) && (!needsWebEngine || context.WebEngine))
                return action;
            if (needsWebEngine && !context.WebEngine && engine?.HandoffWithoutWebEngine == false)
                return null;
            var webUrl = ViewAnnotations.Of(action)?.WebPage ?? ViewAnnotations.Of(owner)?.WebPage;
            return webUrl is null || (webUrl is Binding && !inTemplate) ? null : Handoff(webUrl, owner);
        }

        private bool Hidden(object node) =>
            ViewAnnotations.Of(node) is { } annotation
            && ((annotation.AdminOnly && !context.AdminCapable) || (annotation.StoreHidden && context.IsApple));

        private static HandoffAction Handoff(PropValue url, Block owner) =>
            new() { Url = url, Label = LabelOf(owner) ?? url.AsString() ?? string.Empty };

        private static Block HandoffBlock(string url, string? label) =>
            new()
            {
                Type = "handoff",
                V = MandatoryPrimitives.Version,
                Props = label is null ? ValueMap.Of(("url", url), ("qr", true)) : ValueMap.Of(("url", url), ("label", label), ("qr", true)),
                A11y = label is null ? null : new BlockA11y { Label = label },
            };

        private static string? LabelOf(Block block) =>
            block.A11y?.Label ?? block.Props?.GetValueOrDefault("label")?.AsString();

        private static bool HasBinding(ViewAction action) =>
            action switch
            {
                NavigateAction a => a.Route is Binding,
                PresentAction a => a.Route is Binding,
                CallAction a => a.Url is Binding || HasBinding(a.Body) || HasBinding(a.Then),
                ToggleAction a => HasBinding(a.On) || HasBinding(a.Off),
                SubmitAction a => a.Url is Binding || HasBinding(a.Then),
                EngineAction a => HasBinding(a.Params),
                OpenUrlAction a => a.Url is Binding,
                HandoffAction a => a.Url is Binding,
                _ => false,
            };

        private static bool HasBinding(ValueMap? map) => map is not null && map.Values.Any(v => v is Binding);

        private static bool HasBinding(CallThen? then) =>
            then switch
            {
                NavigateThen t => t.Route is Binding,
                ReplaceThen t => t.Route is Binding,
                _ => false,
            };
    }
}
