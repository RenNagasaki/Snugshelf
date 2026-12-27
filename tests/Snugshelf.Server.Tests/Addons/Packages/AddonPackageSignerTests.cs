using System.IO.Compression;
using System.Text;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Pkcs;
using Snugshelf.Server.Addons.Packages;

namespace Snugshelf.Server.Tests.Addons.Packages;

public sealed class AddonPackageSignerTests
{
    private const string Rfc8032Key1Seed = "9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60";
    private const string Rfc8032Key1Fingerprint = "06e3fd8fda29bb60ab59557de61edb0aecdb231134be30e75b455f8e1b792fa9";
    private const string GoldenDigest = "677090a19de4cfde7f6379a927388a86f5a5f8ec42cda63adb38019a777c5b56";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Private_key_round_trips_through_pkcs8_with_the_same_public_half()
    {
        var key = new AddonSigningKey(new Ed25519PrivateKeyParameters(Convert.FromHexString(Rfc8032Key1Seed)));

        var parsed = AddonSigningKey.Parse(key.ToPkcs8Base64());

        Assert.Equal(Rfc8032Key1Fingerprint, key.PublicKey.Fingerprint);
        Assert.Equal(Rfc8032Key1Fingerprint, parsed.PublicKey.Fingerprint);
        Assert.Equal(key.ToPkcs8Base64(), parsed.ToPkcs8Base64());
    }

    [Fact]
    public void Generated_keys_differ_and_parse_back()
    {
        var first = AddonSigningKey.Generate();
        var second = AddonSigningKey.Generate();

        Assert.NotEqual(first.PublicKey.Fingerprint, second.PublicKey.Fingerprint);
        Assert.Equal(first.PublicKey.Fingerprint, AddonSigningKey.Parse(first.ToPkcs8Base64()).PublicKey.Fingerprint);
    }

    public static TheoryData<string> InvalidPrivateKeys => new()
    {
        "",
        "not base64!",
        Convert.ToBase64String(new byte[32]),
        TestPackages.PublicKey(TestPackages.Key(1)),
        Convert.ToBase64String(PrivateKeyInfoFactory.CreatePrivateKeyInfo(new X25519PrivateKeyParameters(new byte[32])).GetDerEncoded()),
    };

    [Theory]
    [MemberData(nameof(InvalidPrivateKeys))]
    public void Non_ed25519_or_broken_private_key_is_refused(string base64)
    {
        Assert.False(AddonSigningKey.TryParse(base64, out var key));
        Assert.Null(key);
        Assert.Throws<FormatException>(() => AddonSigningKey.Parse(base64));
    }

    [Fact]
    public async Task Packed_golden_folder_has_the_golden_digest_and_a_signature_that_verifies()
    {
        using var folder = PackageFolder.Golden();
        var key = new AddonSigningKey(TestPackages.Key(1));
        using var package = new MemoryStream();

        var content = await AddonPackageSigner.PackAsync(folder.Source, key, package, Ct);

        Assert.Equal(GoldenDigest, content.Digest);
        package.Position = 0;
        var extracted = Assert.IsType<AddonPackageExtracted>(
            await AddonPackageReader.ExtractAsync(package, folder.Staging, AddonPackageLimits.Default, Ct));
        Assert.Equal(GoldenDigest, extracted.Content.Digest);
        Assert.Equal(new AddonSignatureSigned(key.PublicKey.Fingerprint),
            AddonSignature.Verify(extracted.SignatureJson, extracted.Content.SignedText, [key.PublicKey]));
    }

    [Fact]
    public async Task Package_lists_files_in_ordinal_order_with_the_signature_last_and_counts_a_nested_signature_file()
    {
        using var folder = PackageFolder.Golden();
        folder.Add("B.txt", "upper");
        folder.Add("a/signature.json", "nested");
        using var package = new MemoryStream();

        var content = await AddonPackageSigner.PackAsync(folder.Source, new AddonSigningKey(TestPackages.Key(1)), package, Ct);

        package.Position = 0;
        using var zip = new ZipArchive(package, ZipArchiveMode.Read);
        Assert.Equal(["B.txt", "a/signature.json", "addon.json", "lib/Golden.dll", "signature.json"], zip.Entries.Select(e => e.FullName));
        Assert.Equal((await AddonContentDigest.FromFolderAsync(folder.Source, Ct)).Digest, content.Digest);
        Assert.Contains("a/signature.json\n", content.SignedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Equal_input_packs_byte_identical()
    {
        using var folder = PackageFolder.Golden();
        var key = new AddonSigningKey(TestPackages.Key(3));
        using var first = new MemoryStream();
        using var second = new MemoryStream();

        await AddonPackageSigner.PackAsync(folder.Source, key, first, Ct);
        File.SetLastWriteTimeUtc(Path.Combine(folder.Source, "addon.json"), new DateTime(2030, 5, 5, 0, 0, 0, DateTimeKind.Utc));
        await AddonPackageSigner.PackAsync(folder.Source, key, second, Ct);

        Assert.Equal(first.ToArray(), second.ToArray());
    }

    [Fact]
    public async Task Folder_with_a_root_signature_file_is_refused_before_writing()
    {
        using var folder = PackageFolder.Golden();
        folder.Add("signature.json", "{}");
        using var package = new MemoryStream();

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            AddonPackageSigner.PackAsync(folder.Source, new AddonSigningKey(TestPackages.Key(1)), package, Ct));
        Assert.Equal(0, package.Length);
    }

    [Fact]
    public void Test_packages_sign_through_the_signer()
    {
        const string text = "snugshelf-addon-v1\n";

        Assert.Equal(
            AddonPackageSigner.SignatureJson(text, new AddonSigningKey(TestPackages.Key(5))),
            TestPackages.SignatureJsonFor(text, TestPackages.Key(5)));
        var json = Encoding.UTF8.GetBytes(TestPackages.SignatureJsonFor(text, TestPackages.Key(5)));
        Assert.Equal(new AddonSignatureSigned(TestPackages.TrustedKey(TestPackages.Key(5)).Fingerprint),
            AddonSignature.Verify(json, text, [TestPackages.TrustedKey(TestPackages.Key(5))]));
    }
}
