using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace Snugshelf.Integrations.Arr;

/// <summary>
/// API-Key mit Data Protection (ARCHITECTURE §9 „Schlüssel“), Webhook-Secret als Hash (Review GAP-11): 256 Bit Zufall,
/// Base64url im Klartext nur in der Antwort, gespeichert als SHA-256, verglichen in fester Zeit.
/// </summary>
public sealed class ArrSecrets(IDataProtectionProvider dataProtection)
{
    /// <summary>Zweck des Protectors. Ändern macht alle gespeicherten API-Keys unlesbar.</summary>
    public const string ApiKeyPurpose = "Snugshelf.Integrations.ArrInstance.ApiKey";

    private readonly IDataProtector _protector = dataProtection.CreateProtector(ApiKeyPurpose);

    public string ProtectApiKey(string apiKey) => _protector.Protect(apiKey);

    /// <summary>Klartext oder <c>null</c>, wenn der Key-Ring den Wert nicht mehr lesen kann.</summary>
    public string? UnprotectApiKey(string encrypted)
    {
        try
        {
            return _protector.Unprotect(encrypted);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public static string NewWebhookSecret() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string HashWebhookSecret(string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
    }

    public static bool WebhookSecretMatches(string? storedHash, string? secret)
    {
        if (string.IsNullOrEmpty(storedHash) || string.IsNullOrEmpty(secret) || secret.Length > 512)
            return false;
        var expected = Encoding.ASCII.GetBytes(storedHash);
        var actual = Encoding.ASCII.GetBytes(HashWebhookSecret(secret));
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
