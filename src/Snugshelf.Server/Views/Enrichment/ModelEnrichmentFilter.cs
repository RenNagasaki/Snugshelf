using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Catalogue;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Views.Enrichment;

/// <summary>
/// Enrichment of raw operations (VIEWS.md 4.4, 6.4, 9.2): only the operations of <see cref="EnrichedOperations"/> and
/// those with <see cref="EnrichedModelMetadata"/> get the filter. Without the <c>Snugshelf-Catalogue</c> header the answer passes untouched; an unknown hash answers 409
/// <c>catalogue.unknown</c>; a known one enriches the success body and answers with an <c>ETag</c> over the final bytes,
/// the language and the hash, and with <c>Vary: Accept-Language, Snugshelf-Catalogue</c>.
/// </summary>
public static class ModelEnrichmentFilter
{
    public const string Vary = "Accept-Language, " + ClientCatalogueContext.HeaderName;

    /// <summary>Adds the filter to every enriched operation of <paramref name="api"/> (the <c>/api/v1</c> group).</summary>
    public static RouteGroupBuilder AddModelEnrichment(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        // Group conventions run before the endpoint's own (WithName), so the operation id is read when the filter pipeline is built.
        ((IEndpointConventionBuilder)api).Add(builder => builder.FilterFactories.Add((_, next) =>
            builder.Metadata.OfType<IEndpointNameMetadata>().LastOrDefault() is { } name
            && EnrichedModelMetadata.Of(builder.Metadata, name.EndpointName) is { } model
                ? invocation => InvokeAsync(invocation, next, name.EndpointName, model)
                : next));
        return api;
    }

    private static async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next, string operation, string model)
    {
        var http = invocation.HttpContext;
        var services = http.RequestServices;
        var state = await services.GetRequiredService<IClientCatalogueContext>().GetAsync(http.RequestAborted).ConfigureAwait(false);
        switch (state.Status)
        {
            case ClientCatalogueStatus.None:
                return await next(invocation).ConfigureAwait(false);
            case ClientCatalogueStatus.Unknown:
                return ClientCatalogueProblems.Unknown();
        }

        // The handler's own ETag covers the unenriched body; its 304 must never answer an enriched request.
        var ifNoneMatch = http.Request.Headers.IfNoneMatch;
        http.Request.Headers.IfNoneMatch = default;
        object? result;
        try
        {
            result = await next(invocation).ConfigureAwait(false);
        }
        finally
        {
            http.Request.Headers.IfNoneMatch = ifNoneMatch;
        }

        var options = services.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
        JsonNode? body;
        switch (result)
        {
            case null:
                return null;
            case IResult executable:
                var buffered = await ExecuteAsync(http, executable).ConfigureAwait(false);
                if (!IsJsonSuccess(http.Response))
                    return new WrittenResult(buffered);
                body = JsonNode.Parse(buffered);
                break;
            default:
                body = JsonSerializer.SerializeToNode(result, result.GetType(), options);
                break;
        }

        var language = await services.GetRequiredService<IRequestLanguage>().GetAsync(http.RequestAborted).ConfigureAwait(false);
        var context = new ResolveContext(state.Catalogue!, state.Hash!, SnugshelfClaims.IsAdmin(http.User), language);
        var request = await services.GetRequiredService<IEnrichmentRequests>().ForHttpAsync(http, operation, http.RequestAborted).ConfigureAwait(false);
        services.GetRequiredService<IModelEnrichment>().ApplyNode(body, model, context, request);
        var bytes = Serialize(body, options);
        http.Response.Headers.Vary = Vary;
        return HttpMethods.IsGet(http.Request.Method)
            ? ImageEtag.OkOrNotModified(http, bytes, language + "\n" + state.Hash)
            : ImageEtag.Json(bytes);
    }

    /// <summary>Runs <paramref name="result"/> into memory, so status, headers (<c>Location</c>) and body stay as the operation wrote them.</summary>
    private static async Task<byte[]> ExecuteAsync(HttpContext http, IResult result)
    {
        var original = http.Response.Body;
        using var buffer = new MemoryStream();
        http.Response.Body = buffer;
        try
        {
            await result.ExecuteAsync(http).ConfigureAwait(false);
        }
        finally
        {
            http.Response.Body = original;
        }
        return buffer.ToArray();
    }

    private static bool IsJsonSuccess(HttpResponse response) =>
        response.StatusCode is StatusCodes.Status200OK or StatusCodes.Status201Created
        && response.ContentType is { } type && type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase);

    private static byte[] Serialize(JsonNode? body, JsonSerializerOptions options)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = options.Encoder, Indented = options.WriteIndented }))
        {
            if (body is null)
                writer.WriteNullValue();
            else
                body.WriteTo(writer, options);
        }
        return buffer.ToArray();
    }

    /// <summary>The body a result already wrote into memory, with the status and headers it set.</summary>
    private sealed class WrittenResult(byte[] body) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) =>
            body.Length == 0 ? Task.CompletedTask : httpContext.Response.Body.WriteAsync(body, httpContext.RequestAborted).AsTask();
    }
}
