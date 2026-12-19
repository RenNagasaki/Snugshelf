using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Snugshelf.Core.Security;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Security;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Timers;

namespace Snugshelf.Server.Auth;

/// <summary>Namen der Claims im Access-Token (ARCHITECTURE §7, D45). Wie im JWT, ohne Umbenennung durch ASP.NET.</summary>
public static class SnugshelfClaims
{
    public const string Subject = "sub";
    public const string Role = "role";
    public const string AdminRole = "admin";
    public const string UserRole = "user";

    /// <summary>DeviceId (D56), nur in echten Access-Tokens.</summary>
    public const string Device = "did";

    /// <summary>User-ID aus <c>sub</c>, <c>null</c> ohne Anmeldung oder bei ungültigem Wert.</summary>
    public static Guid? UserId(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.Identity?.IsAuthenticated == true && Guid.TryParse(user.FindFirstValue(Subject), out var id) ? id : null;
    }

    public static Guid? DeviceId(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.Identity?.IsAuthenticated == true && Guid.TryParse(user.FindFirstValue(Device), out var id) ? id : null;
    }

    /// <summary>Ausstellzeit des Access-Tokens in ms (<c>iatms</c>), Vergleich mit <c>Device.AccessRevokedAt</c> (D56).</summary>
    public const string IssuedAtMs = "iatms";

    public static long? IssuedAtMsOf(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.Identity?.IsAuthenticated == true
            && long.TryParse(user.FindFirstValue(IssuedAtMs), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var ms)
            ? ms : null;
    }

    public static bool IsAdmin(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.HasClaim(Role, AdminRole);
    }

    /// <summary>Kind of credential; only API key principals carry it (D138).</summary>
    public const string Kind = "kind";

    public const string ApiKeyKind = "api-key";

    /// <summary>The request was authenticated with an API key (never admin, never <c>interactive</c>, D138).</summary>
    public static bool IsApiKey(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.Identity?.IsAuthenticated == true && user.HasClaim(Kind, ApiKeyKind);
    }
}

/// <summary>
/// Authentifizierung und Autorisierung des Hosts (M0 T10): Access-Token im Header <c>Authorization: Bearer</c>,
/// geprüft von <see cref="AccessTokenHandler"/> samt Cache (D45). Die Tests ersetzen das Standard-Schema durch einen
/// eigenen Handler (<c>TestAuthHandler</c>), wo sie keine echte Anmeldung brauchen.
/// </summary>
public static class SnugshelfAuth
{
    public const string Scheme = "Bearer";

    /// <summary>Nur Admins (Rolle <c>admin</c> im Token) aus <c>Admin:AllowedNetworks</c> (§11).</summary>
    public const string AdminPolicy = "admin";

    /// <summary>
    /// Signed in with an access token, not an API key (D138): account management and the event stream. An API key
    /// gets 403 <c>auth.api_key_forbidden</c>.
    /// </summary>
    public const string InteractivePolicy = "interactive";

    public static IServiceCollection AddSnugshelfAuth(this IServiceCollection services)
    {
        services.AddAuthentication(Scheme).AddScheme<AuthenticationSchemeOptions, AccessTokenHandler>(Scheme, null);
        services.AddSingleton<IAuthorizationHandler, AdminNetworkHandler>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, SnugshelfAuthorizationResultHandler>();
        services.AddAuthorizationBuilder()
            .AddPolicy(AdminPolicy, p => p.RequireAuthenticatedUser()
                .RequireClaim(SnugshelfClaims.Role, SnugshelfClaims.AdminRole)
                .AddRequirements(new AdminNetworkRequirement()))
            .AddPolicy(InteractivePolicy, p => p.RequireAuthenticatedUser()
                .AddRequirements(new InteractiveRequirement()));
        services.AddSingleton<IAuthorizationHandler, InteractiveHandler>();
        services.AddSingleton<IFailedAttemptThrottle, FailedAttemptThrottle>();

        services.AddOptions<PasswordHashOptions>();
        services.AddSingleton<IPasswordHasher, Argon2idPasswordHasher>();
        services.AddSingleton<AccessTokenService>();
        services.AddSingleton<UserAuthStateCacheHooks>();
        services.AddSingleton<IUserAuthStateCache, UserAuthStateCache>();
        services.AddSingleton<RefreshReuseCache>();
        services.AddSingleton<AuthRevocation>();
        services.AddSingleton<AuthService>();
        services.AddSingleton<SetupTokenStore>();
        services.AddSingleton<SetupService>();
        services.AddSingleton<AccountCodeService>();
        services.AddSingleton<Users.UserAdminService>();
        services.AddSingleton<Keys.KeyRotationService>();
        foreach (var step in Data.Users.CoreUserDeletionSteps.All)
            services.AddSingleton(step);
        services.AddSingleton<ActivityBuffer>();
        services.AddSingleton<IScheduledTimer>(sp => sp.GetRequiredService<ActivityBuffer>());
        services.AddSingleton<IShutdownStep>(sp => sp.GetRequiredService<ActivityBuffer>());
        // Sicherheits-Audit in der DB (D51). Nur beim Aufruf auflösen, der OpenAPI-Export baut ohne DB.
        services.AddSingleton<SecurityAuditService>();
        services.AddSingleton<ISecurityAudit>(sp => sp.GetRequiredService<SecurityAuditService>());
        return services;
    }
}
