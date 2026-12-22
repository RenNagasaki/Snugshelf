using System.Security.Cryptography;
using System.Text;

namespace Snugshelf.Data.Integrations;

/// <summary>A newly issued webhook secret: <see cref="Plain"/> goes to the caller once, <see cref="Hash"/> is stored.</summary>
public sealed record IssuedWebhookSecret(string Plain, string Hash);

/// <summary>
/// Webhook secrets of service rows (<c>ExternalService.WebhookSecretHash</c>): 256 random bits as base64url, stored as
/// base64 SHA-256 and compared in constant time. The same format as the *arr secrets, so either code verifies either row.
/// </summary>
public static class ServiceWebhookSecrets
{
    /// <summary>A longer presented secret is refused before hashing.</summary>
    public const int MaxSecretLength = 512;

    public static IssuedWebhookSecret Issue()
    {
        var plain = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return new IssuedWebhookSecret(plain, Hash(plain));
    }

    public static string Hash(string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
    }

    /// <summary>Whether <paramref name="secret"/> matches <paramref name="storedHash"/>; <c>false</c> for a row without a hash.</summary>
    public static bool Matches(string? storedHash, string? secret)
    {
        if (string.IsNullOrEmpty(storedHash) || string.IsNullOrEmpty(secret) || secret.Length > MaxSecretLength)
            return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(storedHash), Encoding.ASCII.GetBytes(Hash(secret)));
    }
}
