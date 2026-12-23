using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Devices;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Iptv;

/// <summary>
/// Key check of the <c>/iptv</c> routes (work package m6-iptv, decision 5), only API keys. A key in
/// <c>Authorization: Bearer snk1_...</c> was already checked by <see cref="AccessTokenHandler"/>: its principal or its
/// failure is taken as is, never checked a second time. Otherwise the query parameter <c>api_key</c> goes through
/// <see cref="IApiKeyAuthenticator"/> with the client address; any other <c>Authorization</c> value (a JWT) is ignored.
/// No key is 401 <c>auth.unauthorized</c>. On success <see cref="HttpContext.User"/> is the key principal and
/// <see cref="KeyOf"/> the key, which the absolute URLs carry.
/// </summary>
public sealed class IptvKeyFilter(IApiKeyAuthenticator apiKeys) : IEndpointFilter
{
    public const string QueryParameter = "api_key";

    private const string KeyItem = "snugshelf.iptv.key";
    private const string BearerPrefix = "Bearer ";

    /// <summary>The key this request was accepted with; only after the filter let it through.</summary>
    public static string KeyOf(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Items[KeyItem] as string ?? throw new InvalidOperationException("The IPTV key filter did not run.");
    }

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var http = context.HttpContext;
        if (HeaderKey(http.Request) is { } headerKey)
        {
            if (!SnugshelfClaims.IsApiKey(http.User))
                return Problem(http, AccessTokenHandler.FailureOf(http) ?? new AuthFailure(ProblemCodes.Unauthorized, null));
            http.Items[KeyItem] = headerKey;
            return await next(context).ConfigureAwait(false);
        }

        var queryKey = http.Request.Query[QueryParameter].ToString();
        if (queryKey.Length == 0)
            return Problem(http, new AuthFailure(ProblemCodes.Unauthorized, null));
        var result = await apiKeys.AuthenticateAsync(queryKey, http.Connection.RemoteIpAddress, http.RequestAborted).ConfigureAwait(false);
        if (result.Principal is not { } principal)
            return Problem(http, new AuthFailure(result.Code ?? ProblemCodes.Unauthorized, result.RetryAfter));
        http.User = principal;
        http.Items[KeyItem] = queryKey;
        return await next(context).ConfigureAwait(false);
    }

    private static string? HeaderKey(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        if (!header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
            return null;
        var raw = header[BearerPrefix.Length..].Trim();
        return raw.StartsWith(ApiKeyFormat.Prefix, StringComparison.Ordinal) ? raw : null;
    }

    private static ProblemHttpResult Problem(HttpContext http, AuthFailure failure)
    {
        ProblemLanguage.UseHeaderOnly(http);
        if (failure.RetryAfter is { } wait)
            return ThrottledProblem.Create(http, wait);
        return ApiProblem.Create(StatusCodes.Status401Unauthorized, failure.Code,
            failure.Code == ProblemCodes.ApiKeyInvalid ? "The API key is no longer valid." : "Not signed in.");
    }
}
