using System.Diagnostics.CodeAnalysis;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;

namespace Snugshelf.Server.Addons.Packages;

/// <summary>
/// An Ed25519 publisher key (D174): <see cref="PublicKey"/> is the SubjectPublicKeyInfo DER in base64,
/// <see cref="Fingerprint"/> the lowercase SHA-256 hex of that DER.
/// </summary>
public sealed class PublisherKey
{
    private PublisherKey(string publicKey, string fingerprint, Ed25519PublicKeyParameters parameters)
    {
        PublicKey = publicKey;
        Fingerprint = fingerprint;
        Parameters = parameters;
    }

    public string PublicKey { get; }

    public string Fingerprint { get; }

    internal Ed25519PublicKeyParameters Parameters { get; }

    /// <summary>Parses a base64 SubjectPublicKeyInfo; throws <see cref="FormatException"/> unless it is a canonical Ed25519 key.</summary>
    public static PublisherKey Parse(string base64Spki) =>
        TryParse(base64Spki, out var key) ? key : throw new FormatException("Not a base64 Ed25519 SubjectPublicKeyInfo.");

    /// <summary>
    /// Parses a base64 SubjectPublicKeyInfo. Any other key type and a non-canonical DER encoding are refused, so a
    /// key has exactly one fingerprint.
    /// </summary>
    public static bool TryParse(string? base64Spki, [NotNullWhen(true)] out PublisherKey? key)
    {
        key = null;
        if (string.IsNullOrWhiteSpace(base64Spki))
        {
            return false;
        }
        byte[] der;
        try
        {
            der = Convert.FromBase64String(base64Spki.Trim());
        }
        catch (FormatException)
        {
            return false;
        }
        Ed25519PublicKeyParameters parameters;
        try
        {
            if (PublicKeyFactory.CreateKey(der) is not Ed25519PublicKeyParameters ed25519)
            {
                return false;
            }
            parameters = ed25519;
        }
        catch (Exception e) when (e is ArgumentException or InvalidCastException or IOException or SecurityUtilityException
                                      or InvalidOperationException)
        {
            return false;
        }
        var canonical = SubjectPublicKeyInfoFactory.CreateSubjectPublicKeyInfo(parameters).GetDerEncoded();
        if (!canonical.AsSpan().SequenceEqual(der))
        {
            return false;
        }
        key = new PublisherKey(Convert.ToBase64String(der), AddonContentDigest.Sha256Hex(der), parameters);
        return true;
    }
}
