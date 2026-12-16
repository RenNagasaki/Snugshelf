using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Server.Views.Catalogue;

namespace Snugshelf.Server.Api;

/// <summary><c>POST /clients/catalogues</c> (<c>registerCatalogue</c>, VIEWS.md 3, 6.2).</summary>
public static class ClientCatalogueEndpoints
{
    public static RouteGroupBuilder MapClientCatalogueEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapPost("/clients/catalogues", RegisterAsync)
            .WithTags("Views")
            .WithName("registerCatalogue")
            .WithSummary("Registers what the client can draw and run (view formats, blocks, engines, icons, capabilities) and answers its hash: 201 when new, 200 when known.")
            .WithDescription("The server normalizes the catalogue (entries sorted, versions sorted, duplicates removed) and answers the lowercase hex SHA-256 "
                + "of the normalized JSON; send it as the Snugshelf-Catalogue header on view requests. Register at start, after an app update, after "
                + "viewFormats in getSystemInfo changed and after 409 catalogue.unknown. Any signed-in user, API keys too; a Snugshelf-Catalogue header "
                + "on this request is ignored. Checks in this order: 400 request.invalid for a body over 65536 bytes, over 500 block or 50 engine "
                + "entries, malformed JSON, an unknown platform, input or storePolicy; 406 view.format_unsupported with minClientVersion when no "
                + "format in formats is served; 400 catalogue.primitives_missing with the missing primitive names in errors.blocks.")
            .Accepts<ClientCatalogueRequest>("application/json")
            .RequireAuthorization()
            .Produces<ClientCatalogueRegistered>()
            .Produces<ClientCatalogueRegistered>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status406NotAcceptable);
        return api;
    }

    private static async Task<Results<Ok<ClientCatalogueRegistered>, Created<ClientCatalogueRegistered>, ProblemHttpResult>> RegisterAsync(
        HttpContext context, IViewFormats formats, ClientCatalogueStore store, CancellationToken cancellationToken)
    {
        var result = await ClientCatalogueReader.ReadAsync(context.Request.Body, formats, cancellationToken);
        if (result is not ClientCatalogueReadResult.Accepted accepted)
            return ClientCatalogueProblems.For(result);
        var answer = new ClientCatalogueRegistered(accepted.Hash);
        return await store.RegisterAsync(accepted, cancellationToken)
            ? TypedResults.Created((string?)null, answer)
            : TypedResults.Ok(answer);
    }
}
