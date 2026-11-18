namespace Snugshelf.Server.Http;

/// <summary>
/// Fehler kommen als RFC 9457 <c>application/problem+json</c> mit einem stabilen <c>code</c> (ARCHITECTURE §7).
/// Clients entscheiden und übersetzen über <c>code</c>, <c>title</c> ist nur für Menschen beim Entwickeln.
/// Fachliche Codes (z. B. <c>auth.refresh_revoked</c>) setzen die Endpunkte selbst über <see cref="ApiProblem"/>.
/// </summary>
public static class ProblemCodes
{
    public const string Extension = "code";

    public const string BadRequest = "request.invalid";
    public const string Unauthorized = "auth.unauthorized";
    public const string Forbidden = "auth.forbidden";
    public const string NotFound = "request.not_found";
    public const string MethodNotAllowed = "request.method_not_allowed";
    public const string NotAcceptable = "request.not_acceptable";
    public const string Conflict = "request.conflict";
    public const string PayloadTooLarge = "request.too_large";
    public const string UnsupportedMediaType = "request.unsupported_media_type";
    public const string TooManyRequests = "request.rate_limited";
    public const string InternalError = "server.internal_error";
    public const string Unavailable = "server.unavailable";

    /// <summary>Allgemeiner Code für einen Status, falls der Endpunkt keinen eigenen gesetzt hat.</summary>
    public static string ForStatus(int status) => status switch
    {
        400 => BadRequest,
        401 => Unauthorized,
        403 => Forbidden,
        404 => NotFound,
        405 => MethodNotAllowed,
        406 => NotAcceptable,
        409 => Conflict,
        413 => PayloadTooLarge,
        415 => UnsupportedMediaType,
        429 => TooManyRequests,
        503 => Unavailable,
        >= 500 => InternalError,
        _ => $"http.{status}",
    };

    /// <summary>Für <c>ProblemDetailsOptions.CustomizeProblemDetails</c>: ergänzt <c>code</c>, wenn er fehlt.</summary>
    public static void Apply(ProblemDetailsContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var problem = context.ProblemDetails;
        var status = problem.Status ?? context.HttpContext.Response.StatusCode;
        problem.Status = status;
        if (!problem.Extensions.TryGetValue(Extension, out var code) || code is null)
            problem.Extensions[Extension] = ForStatus(status);
    }
}

/// <summary>Problem-Antwort mit fachlichem Code für Endpunkte.</summary>
public static class ApiProblem
{
    public static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult Create(int status, string code, string title, string? detail = null) =>
        TypedResults.Problem(
            statusCode: status,
            title: title,
            detail: detail,
            extensions: new Dictionary<string, object?> { [ProblemCodes.Extension] = code });
}
