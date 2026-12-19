using System.Globalization;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;

namespace Snugshelf.Server.Auth;

/// <summary>Inhalt eines geprüften Access-Tokens (ARCHITECTURE §7, D45, D56).</summary>
public sealed record AccessTokenClaims(Guid UserId, string Role, long Generation, Guid DeviceId, long IssuedAtMs, DateTimeOffset ExpiresAt);

/// <summary>Ergebnis der Signatur- und Ablaufprüfung, noch ohne Abgleich mit dem Cache.</summary>
public enum AccessTokenStatus
{
    Valid,

    /// <summary>Kaputt, fremd signiert oder ohne nötige Claims.</summary>
    Invalid,

    /// <summary>Unbekannte oder nicht mehr gültige <c>kid</c> (Rotation, T12): Der Client refresht.</summary>
    UnknownKey,

    Expired,
}

/// <summary>
/// Access-Tokens als JWT (HS256) mit dem Schlüssel <see cref="SigningKeyPurpose.AccessToken"/> aus <c>/config/keys</c>,
/// <c>kid</c> im Header. Claims: <c>sub</c>, <c>role</c>, <c>gen</c>, <c>did</c>, <c>iat</c>, <c>iatms</c>, <c>exp</c>.
/// Die Zeit kommt aus <see cref="TimeProvider"/>, nicht aus der Uhr der Bibliothek (Fake-Clock in Tests).
/// </summary>
public sealed class AccessTokenService(ISigningKeys keys, TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    public const string Issuer = "snugshelf";
    public const string Audience = "snugshelf-api";

    public const string GenerationClaim = "gen";
    public const string DeviceClaim = "did";
    public const string IssuedAtMsClaim = "iatms";

    private readonly JsonWebTokenHandler _handler = new() { SetDefaultTimesOnTokenCreation = false, MapInboundClaims = false };

    public (string Token, DateTimeOffset ExpiresAt) Issue(User user, Guid deviceId)
    {
        ArgumentNullException.ThrowIfNull(user);
        var key = keys.Current(SigningKeyPurpose.AccessToken);
        var now = time.GetUtcNow();
        var expires = now + Lifetime;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = Audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            Claims = new Dictionary<string, object>
            {
                [JwtRegisteredClaimNames.Sub] = user.Id.ToString(),
                [SnugshelfClaims.Role] = RoleName(user.Role),
                [GenerationClaim] = user.TokenGeneration,
                [DeviceClaim] = deviceId.ToString(),
                [IssuedAtMsClaim] = now.ToUnixTimeMilliseconds(),
            },
            SigningCredentials = new SigningCredentials(SecurityKey(key), SecurityAlgorithms.HmacSha256),
        };
        return (_handler.CreateToken(descriptor), DateTimeOffset.FromUnixTimeSeconds(expires.ToUnixTimeSeconds()));
    }

    public async Task<(AccessTokenStatus Status, AccessTokenClaims? Claims)> ValidateAsync(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var parameters = new TokenValidationParameters
        {
            ValidIssuer = Issuer,
            ValidAudience = Audience,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            // Ablauf prüfen wir selbst gegen TimeProvider.
            ValidateLifetime = false,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            IssuerSigningKeyResolver = (_, _, kid, _) =>
                kid is not null && keys.Find(SigningKeyPurpose.AccessToken, kid) is { } key ? [SecurityKey(key)] : [],
        };
        var result = await _handler.ValidateTokenAsync(token, parameters).ConfigureAwait(false);
        if (!result.IsValid)
        {
            return result.Exception is SecurityTokenSignatureKeyNotFoundException
                ? (AccessTokenStatus.UnknownKey, null)
                : (AccessTokenStatus.Invalid, null);
        }

        var jwt = (JsonWebToken)result.SecurityToken;
        if (!Guid.TryParse(Claim(jwt, JwtRegisteredClaimNames.Sub), out var userId)
            || !Guid.TryParse(Claim(jwt, DeviceClaim), out var deviceId)
            || Claim(jwt, SnugshelfClaims.Role) is not ({ } role and (SnugshelfClaims.AdminRole or SnugshelfClaims.UserRole))
            || !long.TryParse(Claim(jwt, GenerationClaim), NumberStyles.Integer, CultureInfo.InvariantCulture, out var generation)
            || !long.TryParse(Claim(jwt, IssuedAtMsClaim), NumberStyles.Integer, CultureInfo.InvariantCulture, out var issuedAtMs))
        {
            return (AccessTokenStatus.Invalid, null);
        }

        var expires = new DateTimeOffset(jwt.ValidTo, TimeSpan.Zero);
        if (expires <= time.GetUtcNow())
            return (AccessTokenStatus.Expired, null);
        return (AccessTokenStatus.Valid, new AccessTokenClaims(userId, role, generation, deviceId, issuedAtMs, expires));
    }

    public static string RoleName(UserRole role) => role == UserRole.Admin ? SnugshelfClaims.AdminRole : SnugshelfClaims.UserRole;

    private static string? Claim(JsonWebToken jwt, string name) => jwt.TryGetClaim(name, out var claim) ? claim.Value : null;

    private static SymmetricSecurityKey SecurityKey(SigningKey key) => new(key.Material.ToArray()) { KeyId = key.Kid };
}
