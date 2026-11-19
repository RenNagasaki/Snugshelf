using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace Snugshelf.Server.Auth;

/// <summary>Namen der Claims im Access-Token (ARCHITECTURE §7, D45). Wie im JWT, ohne Umbenennung durch ASP.NET.</summary>
public static class SnugshelfClaims
{
    public const string Subject = "sub";
    public const string Role = "role";
    public const string AdminRole = "admin";
    public const string UserRole = "user";

    /// <summary>User-ID aus <c>sub</c>, <c>null</c> ohne Anmeldung oder bei ungültigem Wert.</summary>
    public static Guid? UserId(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.Identity?.IsAuthenticated == true && Guid.TryParse(user.FindFirstValue(Subject), out var id) ? id : null;
    }

    public static bool IsAdmin(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.HasClaim(Role, AdminRole);
    }
}

/// <summary>
/// Authentifizierung und Autorisierung des Hosts. Bis T10 gibt es kein Access-Token: Der Platzhalter
/// <see cref="PendingBearerHandler"/> meldet niemanden an, jede geschützte Route antwortet 401. Die Tests ersetzen
/// das Standard-Schema durch einen eigenen Handler, T10 durch die echte JWT-Prüfung.
/// </summary>
public static class SnugshelfAuth
{
    public const string Scheme = "Bearer";

    /// <summary>Nur Admins (Rolle <c>admin</c> im Token) aus <c>Admin:AllowedNetworks</c> (§11).</summary>
    public const string AdminPolicy = "admin";

    public static IServiceCollection AddSnugshelfAuth(this IServiceCollection services)
    {
        services.AddAuthentication(Scheme).AddScheme<AuthenticationSchemeOptions, PendingBearerHandler>(Scheme, null);
        services.AddSingleton<IAuthorizationHandler, AdminNetworkHandler>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, SnugshelfAuthorizationResultHandler>();
        services.AddAuthorizationBuilder()
            .AddPolicy(AdminPolicy, p => p.RequireAuthenticatedUser()
                .RequireClaim(SnugshelfClaims.Role, SnugshelfClaims.AdminRole)
                .AddRequirements(new AdminNetworkRequirement()));
        services.AddSingleton<IFailedAttemptThrottle, FailedAttemptThrottle>();
        return services;
    }
}

/// <summary>Platzhalter bis T10: Jeder Request ist anonym. Die Abfrage antwortet mit <c>WWW-Authenticate: Bearer</c>.</summary>
public sealed class PendingBearerHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = SnugshelfAuth.Scheme;
        return base.HandleChallengeAsync(properties);
    }
}
