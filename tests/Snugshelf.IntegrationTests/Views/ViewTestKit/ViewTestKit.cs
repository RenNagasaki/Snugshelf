using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.Server.Addons.OpenApi;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Views.Catalogue;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.IntegrationTests.Views;

/// <summary>The four catalogues every route is checked with.</summary>
public enum KitCatalogue
{
    /// <summary>Only the mandatory primitives, no engines, no icons; web engine, no admin, no store policy.</summary>
    Primitive,

    /// <summary>Every block of catalogue v1, every engine, every icon; web engine, admin capability, no store policy (the WebUI).</summary>
    Full,

    /// <summary>Like <see cref="Full"/> on iOS: store policy <c>apple</c>, no admin capability.</summary>
    Apple,

    /// <summary>tvOS: every block, no web engine, no <c>youtube-embed</c>/<c>trailer-embed</c>, store policy <c>apple</c>, focus input.</summary>
    Tv,
}

/// <summary>A signed-in user of a kit check: the auth header for HTTP and the principal for in-process builds.</summary>
public sealed record KitUser(Guid Id, bool Admin)
{
    public AuthenticationHeaderValue Auth => Admin ? TestAuth.Admin(Id) : TestAuth.User(Id);

    public ClaimsPrincipal Principal => new(new ClaimsIdentity(
        [new Claim(SnugshelfClaims.Subject, Id.ToString()), new Claim(SnugshelfClaims.Role, Admin ? SnugshelfClaims.AdminRole : SnugshelfClaims.UserRole)],
        "Test", SnugshelfClaims.Subject, SnugshelfClaims.Role));
}

/// <summary>
/// Checks for view routes (VIEWS.md 11, plan T8): registers the four <see cref="KitCatalogue"/>s and reads the running
/// host's OpenAPI document once. <see cref="AssertRouteAsync"/> fetches a route for every catalogue over HTTP and runs
/// <see cref="AssertDocument"/> on each, then builds the route in-process and demands that the full catalogue resolves
/// it to exactly what was built. Use one kit per host.
/// </summary>
public sealed partial class ViewTestKit
{
    private readonly TestHost _host;
    private readonly HttpClient _client;
    private readonly Dictionary<KitCatalogue, string> _hashes;
    private readonly Dictionary<string, List<(string Method, string Path)>> _operations;
    private static readonly HashSet<string> EventTypes = [.. typeof(ClientEventTypes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f is { IsLiteral: true } && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!)];

    private ViewTestKit(TestHost host, HttpClient client, Dictionary<KitCatalogue, string> hashes, JsonObject openApi, IReadOnlyList<JsonObject> addonApis)
    {
        _host = host;
        _client = client;
        _hashes = hashes;
        OpenApi = openApi;
        AddonApis = addonApis;
        _operations = new Dictionary<string, List<(string, string)>>(StringComparer.Ordinal);
        foreach (var (path, item) in addonApis.Prepend(openApi).SelectMany(api => api["paths"]!.AsObject()))
        {
            foreach (var (method, operation) in item!.AsObject())
            {
                if (operation?["operationId"]?.GetValue<string>() is not { } id)
                    continue;
                if (!_operations.TryGetValue(id, out var list))
                    _operations[id] = list = [];
                list.Add((method.ToUpperInvariant(), path));
            }
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The host's OpenAPI document; <see cref="SchemaCheck"/> validates against it alone, so addon models are not checked.</summary>
    public JsonObject OpenApi { get; }

    /// <summary>The OpenAPI documents of the loaded addons: their named operations count for <see cref="OperationMatches"/>.</summary>
    public IReadOnlyList<JsonObject> AddonApis { get; }

    public string Hash(KitCatalogue catalogue) => _hashes[catalogue];

    /// <summary>
    /// Registers the four catalogues as <paramref name="registrar"/> (any signed-in user) and reads the OpenAPI document of
    /// the host and of every loaded addon.
    /// </summary>
    public static async Task<ViewTestKit> CreateAsync(TestHost host, HttpClient client, AuthenticationHeaderValue registrar)
    {
        var hashes = new Dictionary<KitCatalogue, string>();
        foreach (var catalogue in Enum.GetValues<KitCatalogue>())
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/clients/catalogues") { Content = new StringContent(Body(catalogue).ToJsonString()) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Headers.Authorization = registrar;
            using var response = await client.SendAsync(request, Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, text);
            hashes[catalogue] = JsonNode.Parse(text)!["hash"]!.GetValue<string>();
        }
        var openApi = JsonNode.Parse(await client.GetStringAsync("/api/v1/openapi.json", Ct))!.AsObject();
        return new ViewTestKit(host, client, hashes, openApi, LoadAddonApis(host));
    }

    /// <summary>The same registered catalogues against another host on the same database (after a restart).</summary>
    public ViewTestKit On(TestHost host, HttpClient client) => new(host, client, _hashes, OpenApi, LoadAddonApis(host));

    private static List<JsonObject> LoadAddonApis(TestHost host)
    {
        var documents = host.Services.GetRequiredService<IAddonOpenApiDocument>();
        return [.. host.Services.GetRequiredService<AddonRegistry>().Addons.Select(documents.Build)];
    }

    /// <summary>The registration body of <paramref name="catalogue"/>.</summary>
    public static JsonObject Body(KitCatalogue catalogue)
    {
        var types = catalogue == KitCatalogue.Primitive
            ? MandatoryPrimitives.Types
            : BlockCatalogueV1.Catalogue.Definitions.Select(d => d.Type).ToList();
        var engines = catalogue switch
        {
            KitCatalogue.Primitive => [],
            KitCatalogue.Tv => ViewEngines.All.Where(e => !e.NeedsWebEngine),
            _ => ViewEngines.All,
        };
        var (platform, webEngine, admin, policy, input) = catalogue switch
        {
            KitCatalogue.Primitive => ("android", true, false, (string?)null, new JsonArray("touch")),
            KitCatalogue.Full => ("web", true, true, null, new JsonArray("pointer", "touch", "focus")),
            KitCatalogue.Apple => ("ios", true, false, ClientCatalogueValues.StorePolicyApple, new JsonArray("touch")),
            _ => ("tvos", false, false, ClientCatalogueValues.StorePolicyApple, new JsonArray("focus")),
        };
        return new JsonObject
        {
            ["client"] = new JsonObject { ["name"] = "kit-" + catalogue.ToString().ToLowerInvariant(), ["version"] = "1.0.0", ["platform"] = platform },
            ["formats"] = new JsonArray(1),
            ["blocks"] = new JsonArray([.. types.Select(t => (JsonNode)new JsonObject { ["type"] = t, ["v"] = new JsonArray(1) })]),
            ["engines"] = new JsonArray([.. engines.Select(e => (JsonNode)new JsonObject { ["type"] = e.Type, ["v"] = e.Version })]),
            ["icons"] = catalogue == KitCatalogue.Primitive ? new JsonArray() : new JsonArray([.. ViewIcons.All.Select(i => (JsonNode)i)]),
            ["capabilities"] = new JsonObject
            {
                ["input"] = input,
                ["webEngine"] = webEngine,
                ["admin"] = admin,
                ["storePolicy"] = policy,
                ["languages"] = new JsonArray("de", "en"),
            },
        };
    }

    /// <summary>
    /// <c>getRootView</c> for <paramref name="route"/> <c>root</c> without a section, else <c>getView</c> or
    /// <c>getViewSection</c> with the route as one encoded query value.
    /// </summary>
    public async Task<HttpResponseMessage> SendAsync(string route, KitCatalogue? catalogue, AuthenticationHeaderValue auth, string? language = "de",
        string? section = null, EntityTagHeaderValue? ifNoneMatch = null, string? rawQuery = null, string? catalogueHash = null)
    {
        var url = section is not null
            ? $"/api/v1/views/sections/{Uri.EscapeDataString(section)}?route={Uri.EscapeDataString(route)}"
            : route == "root" && rawQuery is null ? "/api/v1/views/root" : "/api/v1/views?route=" + Uri.EscapeDataString(route);
        if (rawQuery is not null)
            url += (url.Contains('?', StringComparison.Ordinal) ? "&" : "?") + rawQuery;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = auth;
        if ((catalogueHash ?? (catalogue is { } c ? _hashes[c] : null)) is { } hash)
            request.Headers.Add(ClientCatalogueContext.HeaderName, hash);
        if (language is not null)
            request.Headers.AcceptLanguage.ParseAdd(language);
        if (ifNoneMatch is not null)
            request.Headers.IfNoneMatch.Add(ifNoneMatch);
        return await _client.SendAsync(request, Ct);
    }

    /// <summary>The 200 document (or section) of <paramref name="route"/>.</summary>
    public async Task<JsonObject> GetAsync(string route, KitCatalogue catalogue, KitUser user, string language = "de", string? section = null)
    {
        using var response = await SendAsync(route, catalogue, user.Auth, language, section);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{route} ({catalogue}): {(int)response.StatusCode} {text}");
        return JsonNode.Parse(text)!.AsObject();
    }

    /// <summary>
    /// The whole check of one route for <paramref name="user"/>: for every catalogue a 200 document that passes
    /// <see cref="AssertDocument"/>, and for the full catalogue the resolved document equal to the built one
    /// (<see cref="AssertFullResolvesToBuiltAsync"/>). Returns the documents by catalogue.
    /// </summary>
    public async Task<IReadOnlyDictionary<KitCatalogue, JsonObject>> AssertRouteAsync(string route, KitUser user, string language = "de")
    {
        var documents = new Dictionary<KitCatalogue, JsonObject>();
        foreach (var catalogue in Enum.GetValues<KitCatalogue>())
        {
            var document = await GetAsync(route, catalogue, user, language);
            AssertDocument(document, catalogue, language);
            documents[catalogue] = document;
        }
        await AssertFullResolvesToBuiltAsync(route, user, language);
        return documents;
    }

    /// <summary>
    /// The document rules (VIEWS.md 4, 5, 6.4): only block pairs <paramref name="catalogue"/> reports; every
    /// <c>source.url</c>, <c>source.next</c>, <c>call</c>, <c>submit</c> and toggle URL (in item templates with the bindings
    /// filled per entry) is a documented operation with that id, method and a matching path; every actionable or icon-only
    /// block has an accessible name and every image a label or <c>decorative</c>; every <c>staleOn</c> type is a client
    /// event type; under store policy <c>apple</c> no server text names the media managers or says "download".
    /// </summary>
    public void AssertDocument(JsonObject document, KitCatalogue catalogue, string language = "de")
    {
        var failures = new List<string>();
        Assert.Equal(1, document["format"]!.GetValue<int>());
        Assert.Equal(language, document["lang"]!.GetValue<string>());
        var reported = ((JsonArray)Body(catalogue)["blocks"]!).Select(b => b!["type"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        var apple = catalogue is KitCatalogue.Apple or KitCatalogue.Tv;
        var texts = new List<string>();
        Add(texts, document["title"]);

        foreach (var (block, where) in (document["toolbar"] as JsonArray ?? []).Select((b, i) => (b, $"toolbar[{i}]")))
            CheckBlock(block, null, $"{where}", inTemplate: false);
        foreach (var section in (document["sections"] as JsonArray ?? []).OfType<JsonObject>())
            CheckSection(section);
        if (document["id"] is not null && document["block"] is not null)
            CheckSection(document);

        if (apple)
        {
            foreach (var text in texts.Where(t => BannedWords().IsMatch(t)))
                failures.Add($"apple text: '{text}'");
        }
        Assert.True(failures.Count == 0, $"{document["route"]} ({catalogue}):{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");

        void CheckSection(JsonObject section)
        {
            var id = section["id"]!.GetValue<string>();
            Add(texts, section["title"]);
            foreach (var selector in (section["staleOn"] as JsonArray ?? []).Select(s => s!.GetValue<string>()))
            {
                if (!EventTypes.Contains(selector.Split(':', 2)[0]))
                    failures.Add($"{id}: staleOn '{selector}' is no client event type");
            }
            var data = section["data"] as JsonObject;
            var entries = data?["items"] is JsonArray items ? items.OfType<JsonObject>().ToList()
                : data?["item"] is JsonObject single ? [single] : [];
            if (data?["source"] is JsonObject source)
            {
                var operation = source["operation"]!.GetValue<string>();
                CheckUrl(operation, "GET", source["url"]!.GetValue<string>(), $"{id}.source.url");
                if (source["next"]?.GetValue<string>() is { } next)
                    CheckUrl(operation, "GET", next, $"{id}.source.next");
            }
            foreach (var entry in entries)
            {
                if (entry["labels"] is JsonObject labels)
                    texts.AddRange(labels.Select(l => l.Value?.GetValue<string>() ?? string.Empty));
            }
            CheckBlock(section["block"], entries, $"{id}.block", inTemplate: false);
            CheckBlock(section["empty"], entries, $"{id}.empty", inTemplate: false);
        }

        void CheckBlock(JsonNode? node, List<JsonObject>? entries, string where, bool inTemplate)
        {
            if (node is not JsonObject block)
                return;
            var type = block["type"]!.GetValue<string>();
            var v = block["v"]!.GetValue<int>();
            if (!reported.Contains(type) || v != 1)
                failures.Add($"{where}: {type} v{v} is not reported");
            var props = block["props"] as JsonObject;
            foreach (var (name, value) in props ?? [])
            {
                if (!name.EndsWith("url", StringComparison.OrdinalIgnoreCase) && name is not ("route" or "key" or "icon" or "name" or "style" or "values"))
                    AddDeep(texts, value);
            }
            var a11y = block["a11y"] as JsonObject;
            Add(texts, a11y?["label"]);
            Add(texts, a11y?["hint"]);
            var actionable = block["action"] is not null;
            var iconOnly = type == "icon" || (props?.ContainsKey("icon") == true && props?.ContainsKey("label") != true);
            if ((actionable || iconOnly) && !Named(block, inTemplate))
                failures.Add($"{where}: {type} with {(actionable ? "an action" : "only an icon")} has no accessible name");
            if (type == "image" && a11y?["label"] is null && a11y?["decorative"]?.GetValue<bool>() != true)
                failures.Add($"{where}: image without label or decorative");
            if (block["action"] is JsonObject action)
                CheckAction(action, inTemplate ? entries : null, $"{where}.action");
            foreach (var (child, index) in (block["children"] as JsonArray ?? []).Select((c, i) => (c, i)))
                CheckBlock(child, entries, $"{where}.children[{index}]", inTemplate);
            CheckBlock(block["item"], entries, $"{where}.item", inTemplate: true);
        }

        void CheckAction(JsonObject action, List<JsonObject>? entries, string where)
        {
            var confirm = action["confirm"] as JsonObject;
            Add(texts, confirm?["title"]);
            Add(texts, confirm?["message"]);
            Add(texts, confirm?["confirmLabel"]);
            Add(texts, action["label"]);
            Add(texts, action["then"]?["text"]);
            switch (action["type"]!.GetValue<string>())
            {
                case "call" or "submit":
                    CheckCall(action, entries, where);
                    break;
                case "toggle":
                    CheckCall(action["on"]!.AsObject(), entries, where + ".on");
                    CheckCall(action["off"]!.AsObject(), entries, where + ".off");
                    break;
                case "engine" when catalogue == KitCatalogue.Primitive:
                    failures.Add($"{where}: engine action for a client without engines");
                    break;
                case "openUrl" when catalogue == KitCatalogue.Tv:
                    failures.Add($"{where}: openUrl for a client without a web engine");
                    break;
                case "handoff" when action["url"] is JsonValue url && !url.GetValue<string>().StartsWith("http", StringComparison.Ordinal):
                    failures.Add($"{where}: handoff URL '{url}' is not absolute");
                    break;
                case "handoff" when BoundPath(action["url"]) is { } bound:
                    if (entries is null)
                        failures.Add($"{where}: bound handoff URL outside an item template");
                    foreach (var entry in entries ?? [])
                    {
                        // An absent bound URL means the client offers no control for that entry (VIEWS.md 4.3).
                        if (Resolve(entry, bound) is { } value
                            && (value is not JsonValue text || text.GetValueKind() != JsonValueKind.String || !text.GetValue<string>().StartsWith("https://", StringComparison.Ordinal)))
                            failures.Add($"{where}: bound handoff URL '{value}' of entry {entry["id"]} is not an absolute https URL");
                    }
                    break;
            }
        }

        void CheckCall(JsonObject call, List<JsonObject>? entries, string where)
        {
            var operation = call["operation"]!.GetValue<string>();
            var method = call["method"]!.GetValue<string>();
            if (call["url"] is JsonValue literal)
            {
                CheckUrl(operation, method, literal.GetValue<string>(), where);
                return;
            }
            var path = call["url"]?["$bind"]?.GetValue<string>();
            if (path is null || entries is null)
            {
                failures.Add($"{where}: bound URL outside an item template");
                return;
            }
            // A per-entry action (view.actions) is absent where the caller may not perform it; the client then offers nothing.
            var optional = path.StartsWith("view.actions.", StringComparison.Ordinal);
            foreach (var entry in entries)
            {
                if (Resolve(entry, path) is JsonValue value && value.GetValueKind() == JsonValueKind.String)
                    CheckUrl(operation, method, value.GetValue<string>(), where);
                else if (!optional)
                    failures.Add($"{where}: binding '{path}' is empty for entry {entry["id"]}");
            }
        }

        void CheckUrl(string operation, string method, string url, string where)
        {
            if (!OperationMatches(operation, method, url))
                failures.Add($"{where}: {method} {url} is no documented operation {operation}");
        }
    }

    /// <summary>
    /// Builds <paramref name="route"/> in-process with the user's viewer, resolves it for the full catalogue and demands
    /// the resolved document equal the built one: every block, version, action, engine and icon the builder used is in
    /// catalogue v1, every binding sits on a bindable prop, every URL is an operation and no inline page exceeds 60
    /// entries. Server marks are applied to the built side first (admin content for a non-admin, store-hidden content);
    /// section entries are compared by count (labels and <c>view</c> are added by the resolver).
    /// </summary>
    public async Task AssertFullResolvesToBuiltAsync(string route, KitUser user, string language = "de")
    {
        var services = _host.Services;
        var pipeline = services.GetRequiredService<ViewPipeline>();
        var catalogue = await services.GetRequiredService<ClientCatalogueStore>().FindAsync(_hashes[KitCatalogue.Full], Ct);
        var context = new ResolveContext(catalogue!, _hashes[KitCatalogue.Full], user.Admin, language);
        var call = await pipeline.PrepareAsync(user.Principal, route, context, 1, Ct);
        Assert.NotNull(call);
        var built = await pipeline.BuildAsync(call, Ct);
        Assert.NotNull(built);
        var resolved = pipeline.Finish(built, context, "http://localhost");
        var expected = Comparable(JsonNode.Parse(ViewJson.Serialize(WebUiLinks.Apply(Visible(built, context), "http://localhost")))!.AsObject(), dropEmpty: true);
        var actual = Comparable(JsonNode.Parse(ViewJson.Serialize(resolved))!.AsObject(), dropEmpty: false);
        Assert.Equal(expected.ToJsonString(), actual.ToJsonString());
    }

    /// <summary>Whether <paramref name="operation"/> is documented with <paramref name="method"/> and a path template <paramref name="url"/> fills.</summary>
    public bool OperationMatches(string operation, string method, string url)
    {
        if (!url.StartsWith("/api/v1/", StringComparison.Ordinal) || !_operations.TryGetValue(operation, out var candidates))
            return false;
        var path = url.Split('?', 2)[0].Trim('/').Split('/');
        return candidates.Any(c => string.Equals(c.Method, method, StringComparison.OrdinalIgnoreCase) && PathMatches(c.Path.Trim('/').Split('/'), path));
    }

    private static bool PathMatches(string[] template, string[] path) =>
        template.Length == path.Length
        && template.Zip(path).All(p => p.First.StartsWith('{') ? p.Second.Length > 0 : string.Equals(p.First, p.Second, StringComparison.OrdinalIgnoreCase));

    /// <summary>Every block a server mark would hide for <paramref name="context"/> removed from the built document.</summary>
    private static ViewDocument Visible(ViewDocument document, ResolveContext context)
    {
        bool Hidden(object? node) => ViewAnnotations.Of(node) is { } a && ((a.AdminOnly && !context.AdminCapable) || (a.StoreHidden && context.IsApple));
        Block? Keep(Block block) =>
            Hidden(block) || (block.Type == "button" && Hidden(block.Action)) ? null : block with
            {
                Action = Hidden(block.Action) ? null : block.Action,
                Children = block.Children?.Select(Keep).OfType<Block>().ToList(),
                Item = block.Item is null ? null : Keep(block.Item),
            };
        return document with
        {
            Sections = [.. document.Sections.Where(s => !Hidden(s)).Select(s => s with { Block = Keep(s.Block)! })],
            Toolbar = [.. document.Toolbar.Select(Keep).OfType<Block>()],
        };
    }

    /// <summary>Entries replaced by their count; with <paramref name="dropEmpty"/> data sections without entries and without <c>empty</c> removed.</summary>
    private static JsonObject Comparable(JsonObject document, bool dropEmpty)
    {
        var sections = document["sections"] as JsonArray ?? [];
        foreach (var section in sections.OfType<JsonObject>().ToList())
        {
            if (section["data"] is not JsonObject data)
                continue;
            var count = data["items"] is JsonArray items ? items.Count : data["item"] is null ? 0 : 1;
            if (dropEmpty && count == 0 && section["empty"] is null)
            {
                sections.Remove(section);
                continue;
            }
            data.Remove("items");
            data.Remove("item");
            data["entries"] = count;
        }
        return document;
    }

    private static bool Named(JsonObject block, bool inTemplate)
    {
        if (block["a11y"]?["label"] is JsonValue label && label.GetValue<string>().Length > 0)
            return true;
        if (block["props"]?["label"] is { } prop && (prop is JsonValue || prop["$bind"] is not null))
            return true;
        return inTemplate && BoundText(block);
    }

    private static bool BoundText(JsonObject block) =>
        (block["props"] as JsonObject ?? []).Any(p => p.Key is "title" or "text" or "name" or "label" && p.Value?["$bind"] is not null)
        || (block["children"] as JsonArray ?? []).OfType<JsonObject>().Any(BoundText);

    private static string? BoundPath(JsonNode? value) => value is JsonObject binding ? binding["$bind"]?.GetValue<string>() : null;

    private static JsonNode? Resolve(JsonObject entry, string path)
    {
        JsonNode? node = entry;
        foreach (var segment in path.Split('.'))
            node = node is JsonObject o ? o[segment] : null;
        return node;
    }

    private static void Add(List<string> texts, JsonNode? node)
    {
        if (node is JsonValue value && value.GetValueKind() == JsonValueKind.String)
            texts.Add(value.GetValue<string>());
    }

    private static void AddDeep(List<string> texts, JsonNode? node)
    {
        switch (node)
        {
            case JsonValue:
                Add(texts, node);
                break;
            case JsonArray array:
                foreach (var item in array)
                    AddDeep(texts, item);
                break;
            case JsonObject obj when obj["$bind"] is null:
                foreach (var (name, value) in obj)
                {
                    if (!name.EndsWith("url", StringComparison.OrdinalIgnoreCase) && name is not ("route" or "key" or "value"))
                        AddDeep(texts, value);
                }
                break;
        }
    }

    [GeneratedRegex(@"\b(sonarr|radarr|arr)\b|download", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BannedWords();
}
