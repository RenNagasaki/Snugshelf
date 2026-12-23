using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Views.Catalogue;

/// <summary>Problem answers around the client catalogue (VIEWS.md 3, 6.2, 7.1) with their codes.</summary>
public static class ClientCatalogueProblems
{
    public const string CatalogueRequired = "view.catalogue_required";
    public const string CatalogueUnknown = "catalogue.unknown";
    public const string PrimitivesMissing = "catalogue.primitives_missing";
    public const string FormatUnsupported = "view.format_unsupported";

    /// <summary>Extension of the 406 answer.</summary>
    public const string MinClientVersionExtension = "minClientVersion";

    /// <summary>Extension of 400 answers with field errors, keyed by field name.</summary>
    public const string ErrorsExtension = "errors";

    /// <summary>400: a view request without the <c>Snugshelf-Catalogue</c> header.</summary>
    public static ProblemHttpResult Required() =>
        ApiProblem.Create(StatusCodes.Status400BadRequest, CatalogueRequired, "The Snugshelf-Catalogue header is required.");

    /// <summary>409: the header names no registered catalogue; the client registers again and retries once.</summary>
    public static ProblemHttpResult Unknown() =>
        ApiProblem.Create(StatusCodes.Status409Conflict, CatalogueUnknown, "The catalogue is not registered.");

    /// <summary>406: no format major is shared.</summary>
    public static ProblemHttpResult Unsupported(string? minClientVersion) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status406NotAcceptable,
            title: "No served view format is in the catalogue.",
            extensions: new Dictionary<string, object?>
            {
                [ProblemCodes.Extension] = FormatUnsupported,
                [MinClientVersionExtension] = minClientVersion,
            });

    /// <summary>400 with the missing primitive names under <c>errors.blocks</c>.</summary>
    public static ProblemHttpResult Missing(IReadOnlyList<string> primitives) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: "The catalogue lacks mandatory primitives.",
            extensions: new Dictionary<string, object?>
            {
                [ProblemCodes.Extension] = PrimitivesMissing,
                [ErrorsExtension] = new Dictionary<string, IReadOnlyList<string>> { ["blocks"] = primitives },
            });

    /// <summary>The answer for a refused <c>registerCatalogue</c> body.</summary>
    public static ProblemHttpResult For(ClientCatalogueReadResult refused) => refused switch
    {
        ClientCatalogueReadResult.Invalid invalid =>
            ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "The catalogue is invalid.", text: invalid.Text),
        ClientCatalogueReadResult.FormatUnsupported unsupported => Unsupported(unsupported.MinClientVersion),
        ClientCatalogueReadResult.PrimitivesMissing missing => Missing(missing.Missing),
        _ => throw new ArgumentOutOfRangeException(nameof(refused), refused, "Not a refusal."),
    };
}
