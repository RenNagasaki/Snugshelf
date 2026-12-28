using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Snugshelf.Server.Http;
using Snugshelf.Server.Views.Catalogue;

namespace Snugshelf.Server.Views.Enrichment;

/// <summary>
/// OpenAPI of the enrichment: the <c>ModelView</c> component, optional <c>labels</c> and <c>view</c> on every enriched
/// schema, and on every enriched operation the optional <c>Snugshelf-Catalogue</c> header with its 409.
/// </summary>
public static class EnrichmentOpenApi
{
    private const string ProblemSchema = "ProblemDetails";
    private const string ProblemContentType = "application/problem+json";

    public static void Configure(OpenApiOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ProblemOpenApi.Configure(options);
        options.AddSchemaTransformer(async (schema, context, cancellationToken) =>
        {
            if (schema is not { Properties: { } properties } || options.CreateSchemaReferenceId(context.JsonTypeInfo) is not { } id)
                return;
            if (id == ModelView.SchemaName)
            {
                schema.Required?.Clear();
                schema.Description = "Presentation values of an enriched model (VIEWS.md 4.4); absent values are left out. poster and backdrop are signed image URLs, "
                    + "webUrl the absolute web page of the entry outside this server (a YouTube video), the hand-off target of a client without the engine. "
                    + "actions: per-entry call targets by name, present only when the caller may perform them now; left out when empty.";
                return;
            }
            if (id == ModelAction.SchemaName)
            {
                schema.Description = "A per-entry call target: url is the full /api/v1 URL of the operation the action name stands for, body the JSON body "
                    + "that operation needs for this entry (absent when it takes none).";
                return;
            }
            if (!EnrichedModels.All.Contains(id))
                return;
            properties[ModelView.LabelsProperty] = new OpenApiSchema
            {
                Type = JsonSchemaType.Object,
                AdditionalProperties = new OpenApiSchema { Type = JsonSchemaType.String },
                Description = "Ready texts for the typed values in the request language (VIEWS.md 9.2). Only with a known Snugshelf-Catalogue header.",
            };
            properties[ModelView.Property] = await context.GetOrCreateSchemaAsync(typeof(ModelView), null, cancellationToken).ConfigureAwait(false);
        });
        options.AddOperationTransformer((operation, context, _) =>
        {
            if (EnrichedModelMetadata.Of(context.Description.ActionDescriptor.EndpointMetadata, operation.OperationId) is not null)
                Document(operation, new OpenApiSchemaReference(ProblemSchema, context.Document));
            return Task.CompletedTask;
        });
    }

    private static void Document(OpenApiOperation operation, IOpenApiSchema problem)
    {
        operation.Parameters ??= [];
        if (!operation.Parameters.Any(p => p.Name == ClientCatalogueContext.HeaderName && p.In == ParameterLocation.Header))
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = ClientCatalogueContext.HeaderName,
                In = ParameterLocation.Header,
                Required = false,
                Description = "Hash of a registered client catalogue (registerCatalogue). With it the answer carries labels and view on every enriched model, store policy apple and the admin field rule apply, and the ETag covers language and catalogue; without it the answer is unchanged.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String },
            });
        operation.Responses ??= [];
        if (!operation.Responses.ContainsKey("409"))
            operation.Responses["409"] = new OpenApiResponse
            {
                Description = ClientCatalogueProblems.CatalogueUnknown + ": the Snugshelf-Catalogue hash is not registered; register again and retry once.",
                Content = new Dictionary<string, OpenApiMediaType>(StringComparer.Ordinal)
                {
                    [ProblemContentType] = new OpenApiMediaType { Schema = problem },
                },
            };
    }
}
