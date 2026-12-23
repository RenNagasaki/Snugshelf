using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Devices;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Auth;

/// <summary>
/// Schema <c>Bearer</c> (ARCHITECTURE §7): prüft Signatur, <c>kid</c> und Ablauf des Access-Tokens, dann je Request
/// Generation, Sperre und Device gegen <see cref="IUserAuthStateCache"/> (D45, D56). Ein abgelehntes Token bekommt
/// 401 als problem+json mit <c>auth.token_revoked</c>, <c>auth.token_expired</c> oder <c>auth.unauthorized</c>.
/// Ein gültiger Request meldet die Aktivität an den <see cref="ActivityBuffer"/>.
/// A value with the prefix <c>snk1_</c> is an API key and goes to <see cref="IApiKeyAuthenticator"/> (D138); its 429
/// for a throttled client partition is written here with <c>Retry-After</c>.
/// </summary>
public sealed class AccessTokenHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    AccessTokenService tokens,
    IUserAuthStateCache cache,
    ActivityBuffer activity,
    IApiKeyAuthenticator apiKeys)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    private const string BearerPrefix = "Bearer ";
    private const string FailureCodeItem = "snugshelf.auth.failure";
    private const string RetryAfterItem = "snugshelf.auth.retry-after";

    /// <summary>
    /// The problem code and, for a throttled API key, the retry-after this handler stored for the request when it rejected
    /// the <c>Authorization</c> value; null when it rejected nothing. Lets anonymous routes answer the same failure.
    /// </summary>
    public static AuthFailure? FailureOf(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Items[FailureCodeItem] is string code ? new AuthFailure(code, context.Items[RetryAfterItem] as TimeSpan?) : null;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.NoResult();
        var raw = header[BearerPrefix.Length..].Trim();
        if (raw.Length == 0)
            return Fail(ProblemCodes.Unauthorized, "empty token");
        if (raw.StartsWith(ApiKeyFormat.Prefix, StringComparison.Ordinal))
            return await AuthenticateApiKeyAsync(raw).ConfigureAwait(false);

        var (status, claims) = await tokens.ValidateAsync(raw).ConfigureAwait(false);
        switch (status)
        {
            case AccessTokenStatus.Expired:
                return Fail(ProblemCodes.TokenExpired, "token expired");
            case AccessTokenStatus.UnknownKey:
                return Fail(ProblemCodes.TokenRevoked, "unknown signing key");
            case AccessTokenStatus.Invalid:
                return Fail(ProblemCodes.Unauthorized, "invalid token");
        }

        if (!await cache.IsValidAsync(claims!, Context.RequestAborted).ConfigureAwait(false))
            return Fail(ProblemCodes.TokenRevoked, "token revoked");

        activity.Touch(claims!.UserId, claims.DeviceId);
        var identity = new ClaimsIdentity(
            [
                new Claim(SnugshelfClaims.Subject, claims.UserId.ToString()),
                new Claim(SnugshelfClaims.Role, claims.Role),
                new Claim(SnugshelfClaims.Device, claims.DeviceId.ToString()),
                new Claim(SnugshelfClaims.IssuedAtMs, claims.IssuedAtMs.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new Claim(AccessTokenService.GenerationClaim, claims.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ],
            SnugshelfAuth.Scheme, SnugshelfClaims.Subject, SnugshelfClaims.Role);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SnugshelfAuth.Scheme));
    }

    private async Task<AuthenticateResult> AuthenticateApiKeyAsync(string key)
    {
        var result = await apiKeys.AuthenticateAsync(key, Context.Connection.RemoteIpAddress, Context.RequestAborted).ConfigureAwait(false);
        if (result.Principal is { } principal)
            return AuthenticateResult.Success(new AuthenticationTicket(principal, SnugshelfAuth.Scheme));
        if (result.Status == StatusCodes.Status429TooManyRequests && result.RetryAfter is { } wait)
            Context.Items[RetryAfterItem] = wait;
        return Fail(result.Code ?? ProblemCodes.Unauthorized, "api key rejected");
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        if (Context.Items[RetryAfterItem] is TimeSpan retryAfter)
        {
            await ThrottledProblem.Create(Context, retryAfter).ExecuteAsync(Context).ConfigureAwait(false);
            return;
        }
        var code = Context.Items[FailureCodeItem] as string;
        Response.Headers.WWWAuthenticate = code is null ? SnugshelfAuth.Scheme : $"{SnugshelfAuth.Scheme} error=\"invalid_token\"";
        var (title, text) = code switch
        {
            ProblemCodes.TokenRevoked => ("The access token was revoked. Refresh it.", ProblemText.Of("problems.auth.token_revoked.access_token")),
            ProblemCodes.TokenExpired => ("The access token expired. Refresh it.", ProblemText.Of("problems.auth.token_expired.access_token")),
            ProblemCodes.ApiKeyInvalid => ("The API key is no longer valid.", ProblemText.Of("problems.auth.api_key_invalid.bearer")),
            _ => ("Not signed in.", (ProblemText?)null),
        };
        var status = StatusCodes.Status401Unauthorized;
        await (text is null
            ? ApiProblem.WriteAsync(Context, status, code ?? ProblemCodes.Unauthorized, title)
            : ApiProblem.WriteAsync(Context, status, code!, title, text)).ConfigureAwait(false);
    }

    private AuthenticateResult Fail(string code, string reason)
    {
        Context.Items[FailureCodeItem] = code;
        return AuthenticateResult.Fail(reason);
    }
}

/// <summary>A rejected <c>Authorization</c> value: problem code and, for a throttled client, the wait.</summary>
public sealed record AuthFailure(string Code, TimeSpan? RetryAfter);
