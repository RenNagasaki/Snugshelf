using System.Net;
using System.Security.Claims;
using Snugshelf.Core.Problems;

namespace Snugshelf.Server.Devices;

/// <summary>
/// The only API key check (D138 decision 3), called by <c>AccessTokenHandler</c> for a <c>Bearer</c> value with the
/// prefix <c>snk1_</c> and by route filters that accept a key elsewhere. Known but invalid keys fail with 401
/// <c>auth.api_key_invalid</c>; unknown or malformed ones with 401 <c>auth.unauthorized</c> and a throttle failure, or
/// 429 <c>auth.too_many_attempts</c> with a retry-after while the client partition is throttled.
/// </summary>
public interface IApiKeyAuthenticator
{
    Task<ApiKeyResult> AuthenticateAsync(string key, IPAddress? client, CancellationToken cancellationToken);
}

/// <summary>
/// Principal of a valid key (claims <c>sub</c>, role <c>user</c>, <c>did</c>, <c>kind=api-key</c>, <c>iatms</c>) or a
/// failure with status, problem code and, for 429, the wait.
/// </summary>
public sealed record ApiKeyResult(ClaimsPrincipal? Principal, int Status = StatusCodes.Status200OK, string? Code = null, TimeSpan? RetryAfter = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    string? IProblemOutcome.Message => null;

    public bool Succeeded => Principal is not null;

    public static ApiKeyResult Success(ClaimsPrincipal principal) => new(principal);

    public static ApiKeyResult Fail(int status, string code, TimeSpan? retryAfter = null) => new(null, status, code, retryAfter);
}
