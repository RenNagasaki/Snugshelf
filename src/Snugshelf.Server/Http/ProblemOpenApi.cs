using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Snugshelf.Server.Http;

/// <summary>
/// OpenAPI of the problem answers (VIEWS.md 4.5, 9.3, D173): <c>ProblemDetails</c> documents the extensions <c>code</c>,
/// <c>errors</c> (field name to localized text), <c>addonId</c> and <c>addonCode</c>; the two operations whose
/// <c>errors</c> has another shape answer their 400 with a schema of their own (<c>registerCatalogue</c>:
/// <c>errors.blocks</c>, <c>matchImportSourceItems</c>: a list of <c>{sourceItemId, code}</c>).
/// </summary>
public static class ProblemOpenApi
{
    public const string ProblemSchema = "ProblemDetails";
    public const string CatalogueProblemSchema = "CatalogueProblemDetails";
    public const string ImportBatchProblemSchema = "ImportBatchProblemDetails";

    private const string ProblemContentType = "application/problem+json";
    private const string RegisterCatalogue = "registerCatalogue";
    private const string MatchImportSourceItems = "matchImportSourceItems";

    public static void Configure(OpenApiOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.AddDocumentTransformer((document, _, _) =>
        {
            if (document.Components?.Schemas is not { } schemas || !schemas.TryGetValue(ProblemSchema, out var found) || found is not OpenApiSchema problem)
                return Task.CompletedTask;
            problem.Properties ??= new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal);
            var shared = new Dictionary<string, IOpenApiSchema>(problem.Properties, StringComparer.Ordinal)
            {
                [ProblemCodes.Extension] = Text("The stable problem code for client logic (VIEWS.md 9.3); never shown to the user."),
                ["addonId"] = Text("The id of the addon the problem concerns, when it concerns one."),
                ["addonCode"] = Text("The addon-prefixed code (<addonId>.<code>) an addon answered, when the problem passes one on."),
            };
            problem.Description = "A problem answer (RFC 9457). title is the English developer text, detail the text for the user in the request language.";
            problem.Properties = new Dictionary<string, IOpenApiSchema>(shared, StringComparer.Ordinal)
            {
                [LocalizedProblemDetails.ErrorsExtension] = new OpenApiSchema
                {
                    Type = JsonSchemaType.Object,
                    AdditionalProperties = new OpenApiSchema { Type = JsonSchemaType.String },
                    Description = "Semantic validation of a form target (VIEWS.md 4.5): the JSON body path of each failing field to its text in the request language.",
                },
            };
            schemas[CatalogueProblemSchema] = Variant(shared, "The 400 of registerCatalogue (catalogue.primitives_missing).", new OpenApiSchema
            {
                Type = JsonSchemaType.Object,
                Properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
                {
                    ["blocks"] = new OpenApiSchema
                    {
                        Type = JsonSchemaType.Array,
                        Items = new OpenApiSchema { Type = JsonSchemaType.String },
                        Description = "The primitive names every client must know that the catalogue lacks.",
                    },
                },
            });
            schemas[ImportBatchProblemSchema] = Variant(shared, "The 400 of matchImportSourceItems (import.batch_invalid with errors per entry).", new OpenApiSchema
            {
                Type = JsonSchemaType.Array,
                Items = new OpenApiSchema
                {
                    Type = JsonSchemaType.Object,
                    Required = new HashSet<string>(StringComparer.Ordinal) { "sourceItemId", "code" },
                    Properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
                    {
                        ["sourceItemId"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" },
                        ["code"] = Text("Why this entry was refused."),
                    },
                },
                Description = "The refused entries of the batch.",
            });
            UseFor(document, RegisterCatalogue, CatalogueProblemSchema);
            UseFor(document, MatchImportSourceItems, ImportBatchProblemSchema);
            return Task.CompletedTask;
        });
    }

    private static OpenApiSchema Text(string description) => new() { Type = JsonSchemaType.String, Description = description };

    private static OpenApiSchema Variant(Dictionary<string, IOpenApiSchema> shared, string description, OpenApiSchema errors) =>
        new()
        {
            Type = JsonSchemaType.Object,
            Description = description,
            Properties = new Dictionary<string, IOpenApiSchema>(shared, StringComparer.Ordinal) { [LocalizedProblemDetails.ErrorsExtension] = errors },
        };

    private static void UseFor(OpenApiDocument document, string operationId, string schema)
    {
        var operation = document.Paths.Values.SelectMany(p => p.Operations?.Values.AsEnumerable() ?? []).SingleOrDefault(o => o.OperationId == operationId);
        if (operation?.Responses?.TryGetValue("400", out var response) == true && response.Content?.TryGetValue(ProblemContentType, out var media) == true && media is OpenApiMediaType type)
            type.Schema = new OpenApiSchemaReference(schema, document);
    }
}
