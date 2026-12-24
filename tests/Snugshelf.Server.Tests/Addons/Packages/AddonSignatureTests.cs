using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.X509;
using Snugshelf.Server.Addons.Packages;

namespace Snugshelf.Server.Tests.Addons.Packages;

public sealed class AddonSignatureTests
{
    private const string Rfc8032Key1Spki = "MCowBQYDK2VwAyEA11qYAYKxCrfVS/7TyWQHOg7hcvPapiMlrwIaaPcHURo=";

    [Fact]
    public void Fingerprint_of_rfc_8032_test_key_1_is_the_sha256_of_its_spki()
    {
        var key = PublisherKey.Parse(Rfc8032Key1Spki);

        Assert.Equal("06e3fd8fda29bb60ab59557de61edb0aecdb231134be30e75b455f8e1b792fa9", key.Fingerprint);
        Assert.Equal(Rfc8032Key1Spki, key.PublicKey);
    }

    [Fact]
    public void Rfc_8032_test_key_1_from_its_seed_has_the_same_spki()
    {
        var seed = Convert.FromHexString("9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60");

        Assert.Equal(Rfc8032Key1Spki, TestPackages.PublicKey(new Ed25519PrivateKeyParameters(seed)));
    }

    public static TheoryData<string> InvalidKeys => new()
    {
        "",
        "not base64!",
        Convert.ToBase64String(new byte[32]),
        Convert.ToBase64String(SubjectPublicKeyInfoFactory.CreateSubjectPublicKeyInfo(
            new X25519PrivateKeyParameters(new byte[32]).GeneratePublicKey()).GetDerEncoded()),
        Convert.ToBase64String(Convert.FromBase64String(Rfc8032Key1Spki)[..^1]),
        Convert.ToBase64String([.. Convert.FromBase64String(Rfc8032Key1Spki), 0]),
    };

    [Theory]
    [MemberData(nameof(InvalidKeys))]
    public void Non_ed25519_or_broken_spki_is_refused(string base64)
    {
        Assert.False(PublisherKey.TryParse(base64, out var key));
        Assert.Null(key);
        Assert.Throws<FormatException>(() => PublisherKey.Parse(base64));
    }

    [Fact]
    public async Task Package_signed_by_a_trusted_key_verifies()
    {
        var (content, signature) = await SignedGoldenAsync(TestPackages.Key(1));
        var trusted = TestPackages.TrustedKey(TestPackages.Key(1));

        var result = AddonSignature.Verify(signature, content.SignedText, [TestPackages.TrustedKey(TestPackages.Key(2)), trusted]);

        Assert.Equal(new AddonSignatureSigned(trusted.Fingerprint), result);
    }

    [Fact]
    public async Task Signature_by_an_untrusted_key_names_its_fingerprint_unverified()
    {
        var (content, signature) = await SignedGoldenAsync(TestPackages.Key(1));

        var result = AddonSignature.Verify(signature, content.SignedText, [TestPackages.TrustedKey(TestPackages.Key(2))]);

        Assert.Equal(new AddonSignatureUntrustedKey(TestPackages.TrustedKey(TestPackages.Key(1)).Fingerprint), result);
    }

    [Fact]
    public void No_signature_file_is_unsigned()
    {
        Assert.Equal(new AddonSignatureNone(), AddonSignature.Verify(null, "text", [TestPackages.TrustedKey(TestPackages.Key(1))]));
    }

    [Fact]
    public async Task A_flipped_byte_in_a_signed_file_fails_with_the_trusted_key()
    {
        var ct = TestContext.Current.CancellationToken;
        var key = TestPackages.Key(1);
        var (_, signature) = await SignedGoldenAsync(key);
        using var folder = PackageFolder.Golden();
        File.WriteAllText(Path.Combine(folder.Source, "lib/Golden.dll"), "goldeo");
        var tampered = TestPackages.Build(folder.Source, new TestPackageOptions { SignatureJson = Encoding.UTF8.GetString(signature) });
        var extracted = Assert.IsType<AddonPackageExtracted>(await AddonPackageReader.ExtractAsync(
            new MemoryStream(tampered), folder.Staging, AddonPackageLimits.ForMaxPackageMiB(1), ct));

        var result = AddonSignature.Verify(extracted.SignatureJson, extracted.Content.SignedText, [TestPackages.TrustedKey(key)]);

        Assert.Equal(new AddonSignatureInvalid("mismatch"), result);
    }

    [Fact]
    public async Task A_flipped_signature_bit_fails_with_the_trusted_key()
    {
        var key = TestPackages.Key(1);
        var (content, _) = await SignedGoldenAsync(key);
        using var document = JsonDocument.Parse(TestPackages.SignatureJsonFor(content.SignedText, key));
        var signature = Convert.FromBase64String(document.RootElement.GetProperty("signature").GetString()!);
        signature[10] ^= 1;
        var json = $$"""{"key":"{{TestPackages.TrustedKey(key).Fingerprint}}","signature":"{{Convert.ToBase64String(signature)}}"}""";

        var result = AddonSignature.Verify(Encoding.UTF8.GetBytes(json), content.SignedText, [TestPackages.TrustedKey(key)]);

        Assert.Equal(new AddonSignatureInvalid("mismatch"), result);
    }

    public static TheoryData<string> MalformedSignatures => new()
    {
        "",
        "not json",
        "[]",
        """{"key":"06e3fd8fda29bb60ab59557de61edb0aecdb231134be30e75b455f8e1b792fa9"}""",
        """{"signature":"AAAA"}""",
        """{"key":"06E3FD8FDA29BB60AB59557DE61EDB0AECDB231134BE30E75B455F8E1B792FA9","signature":"" }""",
        """{"key":"06e3fd8f","signature":"AAAA"}""",
        """{"key":1,"signature":"AAAA"}""",
        """{"key":"06e3fd8fda29bb60ab59557de61edb0aecdb231134be30e75b455f8e1b792fa9","signature":"not base64!"}""",
        """{"key":"06e3fd8fda29bb60ab59557de61edb0aecdb231134be30e75b455f8e1b792fa9","signature":"AAAA"}""",
        """{"key":"06e3fd8fda29bb60ab59557de61edb0aecdb231134be30e75b455f8e1b792fa9","signature":"AAAA","extra":1}""",
    };

    [Theory]
    [MemberData(nameof(MalformedSignatures))]
    public void Malformed_signature_json_is_invalid_even_for_an_untrusted_key(string json)
    {
        var result = AddonSignature.Verify(Encoding.UTF8.GetBytes(json), "text", []);

        Assert.Equal(new AddonSignatureInvalid("malformed"), result);
    }

    private static async Task<(AddonContent Content, byte[] Signature)> SignedGoldenAsync(Ed25519PrivateKeyParameters key)
    {
        using var folder = PackageFolder.Golden();
        var bytes = TestPackages.Build(folder.Source, new TestPackageOptions { SigningKey = key });
        var extracted = Assert.IsType<AddonPackageExtracted>(await AddonPackageReader.ExtractAsync(
            new MemoryStream(bytes), folder.Staging, AddonPackageLimits.ForMaxPackageMiB(1), TestContext.Current.CancellationToken));
        return (extracted.Content, extracted.SignatureJson!);
    }
}
