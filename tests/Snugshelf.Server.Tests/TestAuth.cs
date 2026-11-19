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
/// <c>Authorization: Bearer test-&lt;rolle&gt;:&lt;userId&gt;</c>.
/// Ohne oder mit fremdem Header bleibt der Request anonym, dann antwortet der Host wie in Produktion mit 401.
/// </summary>
public sealed class TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Test";
    private const string Prefix = "Bearer test-";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith(Prefix, StringComparison.Ordinal))
            return Task.FromResult(AuthenticateResult.NoResult());
        var parts = header[Prefix.Length..].Split(':', 2);
        if (parts.Length != 2 || !Guid.TryParse(parts[1], out var userId))
            return Task.FromResult(AuthenticateResult.Fail("malformed test token"));

        var identity = new ClaimsIdentity(
            [new Claim(SnugshelfClaims.Subject, userId.ToString()), new Claim(SnugshelfClaims.Role, parts[0])],
            SchemeName, SnugshelfClaims.Subject, SnugshelfClaims.Role);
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
}
