using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Org.BouncyCastle.Crypto.Signers;

namespace Snugshelf.Server.Addons.Packages;

public abstract record AddonSignatureResult;

/// <summary>The signature verifies with the trusted key <see cref="Fingerprint"/> (trust state <c>signed</c>).</summary>
public sealed record AddonSignatureSigned(string Fingerprint) : AddonSignatureResult;

/// <summary>The signature names a key that is not trusted; not verified (trust state <c>unsigned</c>).</summary>
public sealed record AddonSignatureUntrustedKey(string Fingerprint) : AddonSignatureResult;

/// <summary>The package has no <c>signature.json</c> (trust state <c>unsigned</c>).</summary>
public sealed record AddonSignatureNone : AddonSignatureResult;

/// <summary>A malformed <c>signature.json</c> or a signature that fails with a trusted key; refuses the package.</summary>
public sealed record AddonSignatureInvalid(string Reason) : AddonSignatureResult;

/// <summary>Reasons of <see cref="AddonSignatureInvalid"/>.</summary>
public static class AddonSignatureInvalidReasons
{
    /// <summary><c>signature.json</c> is not <c>{ "key": "&lt;fingerprint&gt;", "signature": "&lt;base64 of 64 bytes&gt;" }</c>.</summary>
    public const string Malformed = "malformed";

    /// <summary>The signature does not verify with the trusted key it names.</summary>
    public const string Mismatch = "mismatch";
}

/// <summary>Verifies a package's <c>signature.json</c> (D174): Ed25519 over the UTF-8 bytes of the signed text.</summary>
public static partial class AddonSignature
{
    private const int SignatureLength = 64;

    public static AddonSignatureResult Verify(byte[]? signatureJson, string signedText, IEnumerable<PublisherKey> trustedKeys)
    {
        if (signatureJson is null)
        {
            return new AddonSignatureNone();
        }
        if (!TryRead(signatureJson, out var fingerprint, out var signature))
        {
            return new AddonSignatureInvalid(AddonSignatureInvalidReasons.Malformed);
        }
        var key = trustedKeys.FirstOrDefault(k => k.Fingerprint == fingerprint);
        if (key is null)
        {
            return new AddonSignatureUntrustedKey(fingerprint);
        }
        var verifier = new Ed25519Signer();
        verifier.Init(false, key.Parameters);
        var message = Encoding.UTF8.GetBytes(signedText);
        verifier.BlockUpdate(message, 0, message.Length);
        return verifier.VerifySignature(signature)
            ? new AddonSignatureSigned(fingerprint)
            : new AddonSignatureInvalid(AddonSignatureInvalidReasons.Mismatch);
    }

    private static bool TryRead(byte[] json, out string fingerprint, out byte[] signature)
    {
        fingerprint = "";
        signature = [];
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || root.EnumerateObject().Count() != 2
                || !root.TryGetProperty("key", out var key) || key.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("signature", out var value) || value.ValueKind != JsonValueKind.String)
            {
                return false;
            }
            var keyText = key.GetString()!;
            if (!Fingerprint().IsMatch(keyText))
            {
                return false;
            }
            var bytes = Convert.FromBase64String(value.GetString()!);
            if (bytes.Length != SignatureLength)
            {
                return false;
            }
            fingerprint = keyText;
            signature = bytes;
            return true;
        }
        catch (Exception e) when (e is JsonException or FormatException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"^[0-9a-f]{64}\z")]
    private static partial Regex Fingerprint();
}
