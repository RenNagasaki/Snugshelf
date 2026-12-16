using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Views.Catalogue;

namespace Snugshelf.Server.Views.Engine;

/// <summary>
/// OpenAPI of the view endpoints and the document model (VIEWS.md 7.2: documents are part of <c>openapi.json</c>):
/// <c>PropValue</c> is <c>oneOf</c> a binding (<c>{ "$bind": path }</c>) and any other JSON, <c>ValueMap</c> an object of
/// prop values, <c>BindingPath</c> a dot path string, actions and <c>then</c> <c>oneOf</c> with the discriminator
/// <c>type</c>, and section entries free objects whose schema <c>model</c> names.
/// </summary>
public static class ViewSchemaTransformer
{
    private const string BindingPathPattern = "^[A-Za-z0-9_]+(\\.[A-Za-z0-9_]+){0,7}$";

    public static void Configure(OpenApiOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.AddDocumentTransformer((document, _, _) =>
        {
            if (document.Components?.Schemas is not { } schemas)
                return Task.CompletedTask;
            Replace(schemas, nameof(PropValue), PropValueSchema());
            Replace(schemas, nameof(ValueMap), new OpenApiSchema
            {
                Type = JsonSchemaType.Object,
                AdditionalProperties = new OpenApiSchemaReference(nameof(PropValue), document),
                Description = "Names to prop values (literal JSON or a binding), in document order.",
            });
            Replace(schemas, nameof(BindingPath), PathSchema());
            OneOfInsteadOfAnyOf(schemas, nameof(ViewAction));
            OneOfInsteadOfAnyOf(schemas, nameof(CallThen));
            if (schemas.TryGetValue(nameof(SectionData), out var data) && data is OpenApiSchema { Properties: { } properties })
                properties["items"] = new OpenApiSchema
                {
                    Type = JsonSchemaType.Array | JsonSchemaType.Null,
                    Items = new OpenApiSchema { Type = JsonSchemaType.Object, Description = "An entry of the schema model names." },
                    Description = "The first page of entries (at most 60), each of the schema model names plus labels and view.",
                };
            return Task.CompletedTask;
        });
    }

    /// <summary>The required <c>Snugshelf-Catalogue</c> header and, on <c>getView</c>/<c>getViewSection</c>, the required <c>route</c>.</summary>
    public static Task DocumentViewOperation(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        operation.Parameters ??= [];
        foreach (var parameter in operation.Parameters.OfType<OpenApiParameter>().Where(p => p.Name == Api.ViewEndpoints.RouteParameter && p.In == ParameterLocation.Query))
        {
            parameter.Required = true;
            parameter.Description = "The route of the view, including its own query, URL-encoded as one value (library/0193.../shelf?sort=title).";
        }
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = ClientCatalogueContext.HeaderName,
            In = ParameterLocation.Header,
            Required = true,
            Description = "Hash of a registered client catalogue (registerCatalogue).",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String },
        });
        return Task.CompletedTask;
    }

    private static OpenApiSchema PathSchema() =>
        new() { Type = JsonSchemaType.String, Pattern = BindingPathPattern, Description = "A dot path into the bound entry, 1 to 8 segments." };

    private static OpenApiSchema BindingSchema() =>
        new()
        {
            Type = JsonSchemaType.Object,
            Required = new HashSet<string>(StringComparer.Ordinal) { Binding.Member },
            Properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal) { [Binding.Member] = PathSchema() },
            AdditionalPropertiesAllowed = false,
            Description = "A binding to a value of the bound entry.",
        };

    private static OpenApiSchema PropValueSchema() =>
        new()
        {
            OneOf = [BindingSchema(), new OpenApiSchema
            {
                Not = new OpenApiSchema { Type = JsonSchemaType.Object, Required = new HashSet<string>(StringComparer.Ordinal) { Binding.Member } },
                Description = "A literal: any JSON value but an object with $bind.",
            }],
            Description = "A literal JSON value or a binding { \"$bind\": path }.",
        };

    private static void Replace(IDictionary<string, IOpenApiSchema> schemas, string name, OpenApiSchema schema)
    {
        if (schemas.ContainsKey(name))
            schemas[name] = schema;
    }

    private static void OneOfInsteadOfAnyOf(IDictionary<string, IOpenApiSchema> schemas, string name)
    {
        if (!schemas.TryGetValue(name, out var found) || found is not OpenApiSchema { AnyOf: { Count: > 0 } variants } schema)
            return;
        schema.OneOf = variants;
        schema.AnyOf = null;
        foreach (var variant in variants.OfType<OpenApiSchemaReference>())
        {
            if (variant.Reference.Id is { } id && schemas.TryGetValue(id, out var target) && target is OpenApiSchema concrete)
                concrete.Type ??= JsonSchemaType.Object;
        }
    }
}
