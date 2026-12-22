using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Snugshelf.Data.Integrations;

namespace Snugshelf.Integrations.Arr;

/// <summary>
/// API-Key mit Data Protection (ARCHITECTURE §9 „Schlüssel“). The webhook secret is issued and verified through
/// <see cref="ServiceWebhookSecrets"/>, the same helper the addon services use.
/// </summary>
public sealed class ArrSecrets(IDataProtectionProvider dataProtection)
{
    /// <summary>Zweck des Protectors. Ändern macht alle gespeicherten API-Keys unlesbar.</summary>
    public const string ApiKeyPurpose = ServiceSecretProtection.Purpose;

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
}
