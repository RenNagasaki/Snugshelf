using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Http;
using Snugshelf.Server.Auth;

namespace Snugshelf.Server.Addons.OpenApi;

/// <summary>The OpenAPI document of one loaded addon (ADDONS.md 10, work package scope item 7).</summary>
public interface IAddonOpenApiDocument
{
    JsonObject Build(LoadedAddon addon);
}

/// <summary>
/// Builds an OpenAPI 3.1 document from the addon's endpoint descriptors: one operation per descriptor under its full
/// path, route parameters as path parameters, the declared request and response types as JSON schemas from
/// <see cref="JsonSchemaExporter"/> with the host's serializer options (the wire format). Policy and rate limit are
/// carried as <c>x-snugshelf-policy</c> and <c>x-snugshelf-rate-limit</c>; a named endpoint (contract 1.3.0) carries the
/// operation id <c>&lt;addonId&gt;:&lt;name&gt;</c>, an unnamed one none.
/// </summary>
public sealed class AddonOpenApiDocument(IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json) : IAddonOpenApiDocument
{
    public const string Version = "3.1.1";

    private static readonly JsonSchemaExporterOptions Exporter = new() { TreatNullObliviousAsNonNullable = true };

    public JsonObject Build(LoadedAddon addon)
    {
        ArgumentNullException.ThrowIfNull(addon);
        var manifest = addon.Manifest;
        var info = new JsonObject
        {
            ["title"] = manifest.Names.GetValueOrDefault("en", manifest.Id),
            ["version"] = manifest.Version,
        };
        if (manifest.Descriptions.TryGetValue("en", out var description))
            info["description"] = description;
        if (manifest.License is { } license)
            info["license"] = new JsonObject { ["name"] = license, ["identifier"] = license };

        var paths = new JsonObject();
        foreach (var descriptor in addon.Contributions.Endpoints)
        {
            var (path, parameters) = Path(addon.Id, descriptor.Pattern);
            if (paths[path] is not JsonObject item)
                paths[path] = item = [];
            item[descriptor.Method.ToLowerInvariant()] = Operation(addon.Id, descriptor, parameters);
        }
        return new JsonObject
        {
            ["openapi"] = Version,
            ["info"] = info,
            ["paths"] = paths,
        };
    }

    private JsonObject Operation(string addonId, AddonEndpointDescriptor descriptor, JsonArray parameters)
    {
        var operation = new JsonObject
        {
            ["tags"] = new JsonArray(addonId),
            ["summary"] = descriptor.ToString(),
            ["x-snugshelf-policy"] = PolicyName(descriptor.Policy),
            ["x-snugshelf-rate-limit"] = AddonEndpointDataSource.RateLimit(descriptor.RateLimit),
        };
        if (descriptor.OperationId(addonId) is { } operationId)
            operation.Insert(0, "operationId", operationId);
        if (parameters.Count > 0)
            operation["parameters"] = parameters;
        if (descriptor.RequestType is { } request)
            operation["requestBody"] = new JsonObject { ["required"] = true, ["content"] = JsonContent(request) };
        var responses = new JsonObject();
        foreach (var response in descriptor.Responses)
        {
            responses[response.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture)] = new JsonObject
            {
                ["description"] = ReasonPhrases.GetReasonPhrase(response.StatusCode),
                ["content"] = JsonContent(response.Type),
            };
        }
        if (responses.Count == 0)
            responses["default"] = new JsonObject { ["description"] = "The addon declares no response type." };
        operation["responses"] = responses;
        return operation;
    }

    private JsonObject JsonContent(Type type) => new()
    {
        ["application/json"] = new JsonObject { ["schema"] = json.Value.SerializerOptions.GetJsonSchemaAsNode(type, Exporter) },
    };

    /// <summary>The OpenAPI path of a pattern (constraints, defaults and catch-all markers removed) and its path parameters.</summary>
    public static (string Path, JsonArray Parameters) Path(string addonId, string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var parsed = RoutePatternFactory.Parse(pattern);
        var path = new StringBuilder(AddonEndpointDataSource.Prefix).Append(addonId);
        var parameters = new JsonArray();
        foreach (var segment in parsed.PathSegments)
        {
            path.Append('/');
            foreach (var part in segment.Parts)
            {
                switch (part)
                {
                    case RoutePatternLiteralPart literal:
                        path.Append(literal.Content);
                        break;
                    case RoutePatternSeparatorPart separator:
                        path.Append(separator.Content);
                        break;
                    case RoutePatternParameterPart parameter:
                        path.Append('{').Append(parameter.Name).Append('}');
                        parameters.Add(new JsonObject
                        {
                            ["name"] = parameter.Name,
                            ["in"] = "path",
                            ["required"] = true,
                            ["schema"] = ParameterSchema(parameter),
                        });
                        break;
                }
            }
        }
        return (path.ToString(), parameters);
    }

    private static JsonObject ParameterSchema(RoutePatternParameterPart parameter)
    {
        foreach (var constraint in parameter.ParameterPolicies.Select(p => p.Content))
        {
            switch (constraint)
            {
                case "int":
                    return new JsonObject { ["type"] = "integer", ["format"] = "int32" };
                case "long":
                    return new JsonObject { ["type"] = "integer", ["format"] = "int64" };
                case "bool":
                    return new JsonObject { ["type"] = "boolean" };
                case "guid":
                    return new JsonObject { ["type"] = "string", ["format"] = "uuid" };
            }
        }
        return new JsonObject { ["type"] = "string" };
    }

    private static string PolicyName(AddonEndpointPolicy policy) => policy switch
    {
        AddonEndpointPolicy.Api => "api",
        AddonEndpointPolicy.Admin => SnugshelfAuth.AdminPolicy,
        AddonEndpointPolicy.Interactive => SnugshelfAuth.InteractivePolicy,
        _ => throw new ArgumentOutOfRangeException(nameof(policy), policy, null),
    };
}
