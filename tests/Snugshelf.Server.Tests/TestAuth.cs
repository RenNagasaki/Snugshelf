using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Snugshelf.Server.Auth;

namespace Snugshelf.Server.Tests;

/// <summary>
/// Test-Anmeldung ohne echtes Access-Token (seit T7, die echte Prüfung kommt seit T10 aus <c>AccessTokenHandler</c>):
/// <c>Authorization: Bearer test-&lt;rolle&gt;:&lt;userId&gt;</c>, with <c>test-user+api-key:&lt;userId&gt;</c> as an API key
/// principal (claim <c>kind=api-key</c>, D138).
/// Ohne oder mit fremdem Header bleibt der Request anonym, dann antwortet der Host wie in Produktion mit 401.
/// </summary>
public sealed class TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Test";
    private const string Prefix = "Bearer test-";
    internal const string ApiKeySuffix = "+api-key";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith(Prefix, StringComparison.Ordinal))
            return Task.FromResult(AuthenticateResult.NoResult());
        var parts = header[Prefix.Length..].Split(':', 2);
        if (parts.Length != 2 || !Guid.TryParse(parts[1], out var userId))
            return Task.FromResult(AuthenticateResult.Fail("malformed test token"));

        var role = parts[0];
        List<Claim> claims = [new Claim(SnugshelfClaims.Subject, userId.ToString())];
        if (role.EndsWith(ApiKeySuffix, StringComparison.Ordinal))
        {
            role = role[..^ApiKeySuffix.Length];
            claims.Add(new Claim(SnugshelfClaims.Kind, SnugshelfClaims.ApiKeyKind));
        }
        claims.Add(new Claim(SnugshelfClaims.Role, role));
        var identity = new ClaimsIdentity(claims, SchemeName, SnugshelfClaims.Subject, SnugshelfClaims.Role);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}

public static class TestAuth
{
    /// <summary>Ersetzt das Standard-Schema des Hosts durch <see cref="TestAuthHandler"/>.</summary>
    public static IServiceCollection AddTestAuth(this IServiceCollection services)
    {
        services.AddAuthentication(o => o.DefaultScheme = TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, null);
        return services;
    }

    /// <summary>Argon2id mit kleinsten Parametern: Die Tests prüfen den Ablauf, nicht die Härte.</summary>
    public static IServiceCollection AddFastPasswordHashing(this IServiceCollection services) =>
        services.Configure<PasswordHashOptions>(o =>
        {
            o.MemoryKib = 64;
            o.Iterations = 1;
        });

    public static AuthenticationHeaderValue Admin(Guid userId) => new("Bearer", $"test-{SnugshelfClaims.AdminRole}:{userId}");

    public static AuthenticationHeaderValue User(Guid userId) => new("Bearer", $"test-{SnugshelfClaims.UserRole}:{userId}");

    /// <summary>An API key principal: role <c>user</c> and claim <c>kind=api-key</c> (D138).</summary>
    public static AuthenticationHeaderValue ApiKey(Guid userId) =>
        new("Bearer", $"test-{SnugshelfClaims.UserRole}{TestAuthHandler.ApiKeySuffix}:{userId}");
}
