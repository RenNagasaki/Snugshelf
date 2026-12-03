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

    /// <summary>501: Endpunkt oder Filter angelegt, Umsetzung folgt mit einem Plan (M2 Welle 0b, Stubs).</summary>
    public const string NotImplemented = "request.not_implemented";
    public const string TooManyRequests = "request.rate_limited";
    /// <summary>Progressive Verzögerung nach Fehlversuchen (§11), <c>Retry-After</c> nennt die Wartezeit.</summary>
    public const string TooManyAttempts = "auth.too_many_attempts";
    /// <summary>Admin-Funktion aus einem Netz außerhalb von <c>Admin:AllowedNetworks</c> (§11).</summary>
    public const string AdminNetworkDenied = "auth.admin_network_denied";
    /// <summary>Access-Token mit alter Generation, gesperrtem oder gelöschtem User, widerrufenem Device oder ungültiger <c>kid</c> (D45, D56). Der Client refresht einmal.</summary>
    public const string TokenRevoked = "auth.token_revoked";
    /// <summary>Access-Token abgelaufen, der Client refresht.</summary>
    public const string TokenExpired = "auth.token_expired";
    public const string InvalidCredentials = "auth.invalid_credentials";
    /// <summary>Richtiges Passwort, aber gesperrter User.</summary>
    public const string UserDisabled = "auth.user_disabled";
    /// <summary>Refresh-Token unbekannt, abgelaufen oder widerrufen (D29): der Client meldet sich neu an.</summary>
    public const string RefreshRevoked = "auth.refresh_revoked";
    /// <summary>Wiederholung im Reuse-Intervall nach einem Neustart (D29): ohne Widerruf, der Client meldet sich neu an.</summary>
    public const string RefreshRetryUnavailable = "auth.refresh_retry_unavailable";
    public const string PasswordInvalid = "auth.password_invalid";
    public const string NameInvalid = "user.name_invalid";
    public const string NameTaken = "user.name_taken";
    /// <summary>Unbekannter User oder Systemuser wie <c>deleted</c> (§7: jede Änderung an ihnen → 404).</summary>
    public const string UserNotFound = "user.not_found";
    /// <summary>Sperren, Löschen oder Herabstufen des letzten aktiven Admins (D38).</summary>
    public const string LastAdmin = "user.last_admin";
    /// <summary>Eigene Sperre oder eigene Löschung (D38).</summary>
    public const string SelfLockout = "user.self_lockout";
    /// <summary>Einladungs- oder Reset-Code unbekannt, abgelaufen oder schon eingelöst (D42). Ein Code für alle Fälle.</summary>
    public const string CodeInvalid = "auth.code_invalid";
    /// <summary><c>/setup</c> ohne oder mit falschem Setup-Token (D18).</summary>
    public const string SetupTokenInvalid = "setup.token_invalid";
    /// <summary><c>/setup</c>, nachdem es einen Admin gibt (D18).</summary>
    public const string SetupCompleted = "setup.completed";
    /// <summary>API key known but invalid (deleted, raised generation, disabled user, revoked device, D138); no refresh.</summary>
    public const string ApiKeyInvalid = "auth.api_key_invalid";
    /// <summary>API key on a route of policy <c>interactive</c> (account management, event stream, D138).</summary>
    public const string ApiKeyForbidden = "auth.api_key_forbidden";
    /// <summary>Device code not approved yet; poll again after <c>interval</c>.</summary>
    public const string DeviceCodePending = "auth.device_code_pending";
    /// <summary>Device code polled before <c>interval</c> passed; add 5 s to the interval (RFC 8628 3.5).</summary>
    public const string DeviceCodeSlowDown = "auth.device_code_slow_down";
    public const string DeviceCodeDenied = "auth.device_code_denied";
    /// <summary>Device code unknown, expired, redeemed or its approval no longer valid.</summary>
    public const string DeviceCodeInvalid = "auth.device_code_invalid";
    /// <summary>A user has the maximum number of not deleted API keys.</summary>
    public const string ApiKeyLimitReached = "apikey.limit_reached";
    /// <summary>Unknown device or a device of another user.</summary>
    public const string DeviceNotFound = "device.not_found";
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

    /// <summary>401 für Endpunkte, die den angemeldeten User brauchen, aber keine <c>sub</c>-Claim finden.</summary>
    public static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult NotSignedIn() =>
        Create(StatusCodes.Status401Unauthorized, ProblemCodes.Unauthorized, "Not signed in.");

    /// <summary>501 für Endpunkte, die Welle 0 anlegt und ein Plan füllt.</summary>
    public static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult NotImplemented() =>
        Create(StatusCodes.Status501NotImplemented, ProblemCodes.NotImplemented, "Not available yet.");

    /// <summary><c>Retry-After</c> in ganzen Sekunden, mindestens 1 (429 aus Rate-Limit und Drosselung).</summary>
    public static void SetRetryAfter(HttpResponse response, TimeSpan wait)
    {
        ArgumentNullException.ThrowIfNull(response);
        response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Schreibt die Problem-Antwort direkt, für Middleware ohne Endpunkt (Rate-Limit, Admin-Netze).</summary>
    public static async Task WriteAsync(HttpContext context, int status, string code, string title, string? detail = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Response.StatusCode = status;
        var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails { Status = status, Title = title, Detail = detail };
        problem.Extensions[ProblemCodes.Extension] = code;
        var writer = context.RequestServices.GetRequiredService<IProblemDetailsService>();
        await writer.WriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem }).ConfigureAwait(false);
    }
}
