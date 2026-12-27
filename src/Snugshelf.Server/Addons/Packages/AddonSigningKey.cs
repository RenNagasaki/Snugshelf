using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;

namespace Snugshelf.Server.Addons.Packages;

/// <summary>
/// The private half of a publisher key (D175): an Ed25519 key stored as PKCS#8 DER in base64; <see cref="PublicKey"/>
/// is its <see cref="PublisherKey"/>.
/// </summary>
public sealed class AddonSigningKey
{
    private const int SeedLength = 32;

    public AddonSigningKey(Ed25519PrivateKeyParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        Parameters = parameters;
        PublicKey = PublisherKey.Parse(Convert.ToBase64String(
            SubjectPublicKeyInfoFactory.CreateSubjectPublicKeyInfo(parameters.GeneratePublicKey()).GetDerEncoded()));
    }

    public PublisherKey PublicKey { get; }

    internal Ed25519PrivateKeyParameters Parameters { get; }

    /// <summary>A new key from the system random number generator.</summary>
    public static AddonSigningKey Generate()
    {
        var seed = RandomNumberGenerator.GetBytes(SeedLength);
        try
        {
            return new AddonSigningKey(new Ed25519PrivateKeyParameters(seed));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
        }
    }

    /// <summary>The PKCS#8 DER of the key in base64, the format of the private key file.</summary>
    public string ToPkcs8Base64() => Convert.ToBase64String(PrivateKeyInfoFactory.CreatePrivateKeyInfo(Parameters).GetDerEncoded());

    /// <summary>Parses a base64 PKCS#8 key; throws <see cref="FormatException"/> unless it is an Ed25519 private key.</summary>
    public static AddonSigningKey Parse(string base64Pkcs8) =>
        TryParse(base64Pkcs8, out var key) ? key : throw new FormatException("Not a base64 PKCS#8 Ed25519 private key.");

    public static bool TryParse(string? base64Pkcs8, [NotNullWhen(true)] out AddonSigningKey? key)
    {
        key = null;
        if (string.IsNullOrWhiteSpace(base64Pkcs8))
        {
            return false;
        }
        try
        {
            if (PrivateKeyFactory.CreateKey(Convert.FromBase64String(base64Pkcs8.Trim())) is not Ed25519PrivateKeyParameters parameters)
            {
                return false;
            }
            key = new AddonSigningKey(parameters);
            return true;
        }
        catch (Exception e) when (e is FormatException or ArgumentException or InvalidCastException or IOException
                                      or SecurityUtilityException or InvalidOperationException)
        {
            return false;
        }
    }
}
