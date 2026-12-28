using System.IO.Compression;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Parameters;
using Snugshelf.Server.Addons.Packages;
using Snugshelf.Server.Cli;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Tests.Addons.Packages;

public sealed class AddonsCommandTests : IDisposable
{
    private const string Rfc8032Key1Seed = "9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60";
    private const string Rfc8032Key1Spki = "MCowBQYDK2VwAyEA11qYAYKxCrfVS/7TyWQHOg7hcvPapiMlrwIaaPcHURo=";
    private const string Rfc8032Key1Fingerprint = "06e3fd8fda29bb60ab59557de61edb0aecdb231134be30e75b455f8e1b792fa9";

    private const string ValidManifest =
        """
        {
          "id": "org.example.packed",
          "version": "2.1.0",
          "contract": ">=1.6 <2",
          "entry": { "assembly": "Packed.dll", "type": "Packed.PackedAddon" },
          "names": { "en": "Packed" }
        }
        """;

    private readonly PackageFolder folder = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => folder.Dispose();

    private string PathIn(string name) => Path.Combine(folder.Root, name);

    private static async Task<(int Code, string Output, string Error)> RunAsync(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await CliDispatcher.RunAsync(["addons", .. args], output, error, Ct);
        return (code, output.ToString(), error.ToString());
    }

    private string WritePrivateKey(Ed25519PrivateKeyParameters parameters, string name = "signing.private")
    {
        var path = PathIn(name);
        File.WriteAllText(path, new AddonSigningKey(parameters).ToPkcs8Base64() + "\n");
        return path;
    }

    private void AddValidAddon()
    {
        folder.Add("addon.json", ValidManifest);
        folder.Add("Packed.dll", "binary");
        folder.Add("translations/en.json", "{}");
    }

    [Fact]
    public async Task Keygen_writes_a_pair_whose_public_key_parses_and_prints_its_fingerprint()
    {
        var (code, output, _) = await RunAsync("keygen", "--private", PathIn("a.private"), "--public", PathIn("a.pub"));

        Assert.Equal(ExitCodes.Ok, code);
        var publicKey = PublisherKey.Parse(File.ReadAllText(PathIn("a.pub")));
        var privateKey = AddonSigningKey.Parse(File.ReadAllText(PathIn("a.private")));
        Assert.Equal(publicKey.Fingerprint + Environment.NewLine, output);
        Assert.Equal(publicKey.Fingerprint, privateKey.PublicKey.Fingerprint);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(PathIn("a.private")));
        }
    }

    [Fact]
    public async Task Keygen_refuses_an_existing_private_file_with_73_and_writes_nothing()
    {
        File.WriteAllText(PathIn("a.private"), "keep");

        var (code, _, error) = await RunAsync("keygen", "--private", PathIn("a.private"), "--public", PathIn("a.pub"));

        Assert.Equal(ExitCodes.CannotCreate, code);
        Assert.Equal("keep", File.ReadAllText(PathIn("a.private")));
        Assert.False(File.Exists(PathIn("a.pub")));
        Assert.Contains("already exists", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Keygen_refuses_an_existing_public_file_with_73_and_writes_no_private_key()
    {
        File.WriteAllText(PathIn("a.pub"), "keep");

        var (code, _, _) = await RunAsync("keygen", "--private", PathIn("a.private"), "--public", PathIn("a.pub"));

        Assert.Equal(ExitCodes.CannotCreate, code);
        Assert.Equal("keep", File.ReadAllText(PathIn("a.pub")));
        Assert.False(File.Exists(PathIn("a.private")));
    }

    [Fact]
    public async Task Keygen_into_a_missing_folder_is_73()
    {
        var (code, _, _) = await RunAsync("keygen", "--private", PathIn("missing/a.private"), "--public", PathIn("a.pub"));

        Assert.Equal(ExitCodes.CannotCreate, code);
        Assert.False(File.Exists(PathIn("a.pub")));
    }

    public static TheoryData<string[]> BadArguments => new()
    {
        Array.Empty<string>(),
        new[] { "bogus" },
        new[] { "keygen" },
        new[] { "keygen", "--private", "a" },
        new[] { "keygen", "--private", "a", "--public", "a" },
        new[] { "keygen", "--private", "a", "--public", "b", "extra" },
        new[] { "keygen", "--private", "a", "--private", "b" },
        new[] { "public-key", "--out", "b" },
        new[] { "public-key", "a", "--out" },
        new[] { "pack", "dir", "--key", "k" },
        new[] { "pack", "dir", "--key", "k", "--out", "o", "--force", "x" },
        new[] { "pack", "dir", "--key", "k", "--version", "1.0.0" },
        new[] { "pack", "dir", "--key", "k", "--out", "o", "--version" },
        new[] { "pack", "dir", "--key", "k", "--out", "o", "--version", "" },
        new[] { "pack", "dir", "--key", "k", "--out", "o", "--version", "1.0.0", "--version", "1.0.1" },
        new[] { "fingerprint" },
        new[] { "fingerprint", "a", "b" },
    };

    [Theory]
    [MemberData(nameof(BadArguments))]
    public async Task Bad_arguments_are_64_with_the_usage(string[] args)
    {
        var (code, output, error) = await RunAsync(args);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Equal("", output);
        Assert.Contains("snugshelf addons pack <folder> --key <private file> --out <file>", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Public_key_of_a_generated_private_key_writes_the_same_public_key()
    {
        await RunAsync("keygen", "--private", PathIn("a.private"), "--public", PathIn("a.pub"));

        var (code, output, _) = await RunAsync("public-key", PathIn("a.private"), "--out", PathIn("b.pub"));

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Equal(File.ReadAllText(PathIn("a.pub")), File.ReadAllText(PathIn("b.pub")));
        Assert.Equal(PublisherKey.Parse(File.ReadAllText(PathIn("b.pub"))).Fingerprint + Environment.NewLine, output);
    }

    [Fact]
    public async Task Public_key_of_rfc_8032_key_1_is_its_spki()
    {
        var privatePath = WritePrivateKey(new Ed25519PrivateKeyParameters(Convert.FromHexString(Rfc8032Key1Seed)));

        var (code, output, _) = await RunAsync("public-key", privatePath, "--out", PathIn("rfc.pub"));

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Equal(Rfc8032Key1Spki + "\n", File.ReadAllText(PathIn("rfc.pub")));
        Assert.Equal(Rfc8032Key1Fingerprint + Environment.NewLine, output);
    }

    [Fact]
    public async Task Public_key_refuses_an_existing_output_with_73()
    {
        var privatePath = WritePrivateKey(TestPackages.Key(1));
        File.WriteAllText(PathIn("b.pub"), "keep");

        var (code, _, _) = await RunAsync("public-key", privatePath, "--out", PathIn("b.pub"));

        Assert.Equal(ExitCodes.CannotCreate, code);
        Assert.Equal("keep", File.ReadAllText(PathIn("b.pub")));
    }

    [Theory]
    [InlineData("not a key")]
    [InlineData(Rfc8032Key1Spki)]
    [InlineData(null)]
    public async Task Public_key_of_an_invalid_or_missing_private_key_is_65_without_output(string? content)
    {
        if (content is not null)
        {
            File.WriteAllText(PathIn("bad.private"), content);
        }

        var (code, _, _) = await RunAsync("public-key", PathIn("bad.private"), "--out", PathIn("b.pub"));

        Assert.Equal(ExitCodes.DataError, code);
        Assert.False(File.Exists(PathIn("b.pub")));
    }

    [Fact]
    public async Task Pack_writes_a_package_that_extracts_verifies_signed_and_has_the_source_digest()
    {
        AddValidAddon();
        var key = new AddonSigningKey(TestPackages.Key(7));
        var keyPath = WritePrivateKey(TestPackages.Key(7));
        var source = await AddonContentDigest.FromFolderAsync(folder.Source, Ct);

        var (code, output, _) = await RunAsync("pack", folder.Source, "--key", keyPath, "--out", PathIn("packed.snugaddon"));

        Assert.Equal(ExitCodes.Ok, code);
        await using var package = File.OpenRead(PathIn("packed.snugaddon"));
        var extracted = Assert.IsType<AddonPackageExtracted>(
            await AddonPackageReader.ExtractAsync(package, folder.Staging, AddonPackageLimits.Default, Ct));
        Assert.Equal(source.Digest, extracted.Content.Digest);
        Assert.Equal(new AddonSignatureSigned(key.PublicKey.Fingerprint),
            AddonSignature.Verify(extracted.SignatureJson, extracted.Content.SignedText, [key.PublicKey]));
        var nl = Environment.NewLine;
        Assert.Equal(
            $"id: org.example.packed{nl}version: 2.1.0{nl}content digest: {source.Digest}{nl}fingerprint: {key.PublicKey.Fingerprint}{nl}",
            output);
    }

    private async Task<string> PackVersionAsync(string source, string version, string name)
    {
        var (code, output, error) = await RunAsync("pack", source, "--key", WritePrivateKey(TestPackages.Key(1)),
            "--out", PathIn(name), "--version", version);
        Assert.Equal((ExitCodes.Ok, ""), (code, error));
        var printed = output.Split(Environment.NewLine).Single(l => l.StartsWith("version: ", StringComparison.Ordinal))["version: ".Length..];
        using var manifest = JsonDocument.Parse(await ReadPackedManifestAsync(name));
        Assert.Equal(printed, manifest.RootElement.GetProperty("version").GetString());
        return printed;
    }

    private async Task<string> ReadPackedManifestAsync(string name)
    {
        await using var zip = await ZipFile.OpenReadAsync(PathIn(name), Ct);
        using var reader = new StreamReader(await zip.GetEntry("addon.json")!.OpenAsync(Ct));
        return await reader.ReadToEndAsync(Ct);
    }

    [Fact]
    public async Task Pack_with_a_version_changes_only_the_version_of_the_packed_manifest()
    {
        const string manifest =
            """
            {
              "descriptions": { "version": "2.1.0", "de": "B\u00fccher & <mehr>" },
              "id": "org.example.packed",   "version" : "2.1.0",
              "contract": ">=1.6 <2",
              "entry": { "assembly": "Packed.dll", "type": "Packed.PackedAddon" },
              "names": { "en": "Packed" }
            }
            """;
        folder.Add("addon.json", manifest);
        folder.Add("Packed.dll", "binary");
        var key = new AddonSigningKey(TestPackages.Key(1));

        Assert.Equal("0.1.0-edge.42", await PackVersionAsync(folder.Source, "0.1.0-edge.42", "v.snugaddon"));

        Assert.Equal(manifest.Replace("\"version\" : \"2.1.0\"", "\"version\" : \"0.1.0-edge.42\"", StringComparison.Ordinal),
            await ReadPackedManifestAsync("v.snugaddon"));
        Assert.Equal(manifest, await File.ReadAllTextAsync(Path.Combine(folder.Source, "addon.json"), Ct));
        await using var package = File.OpenRead(PathIn("v.snugaddon"));
        var extracted = Assert.IsType<AddonPackageExtracted>(
            await AddonPackageReader.ExtractAsync(package, folder.Staging, AddonPackageLimits.Default, Ct));
        Assert.Equal(new AddonSignatureSigned(key.PublicKey.Fingerprint),
            AddonSignature.Verify(extracted.SignatureJson, extracted.Content.SignedText, [key.PublicKey]));
    }

    [Theory]
    [InlineData("0.1.0-dev")]
    [InlineData("0.0.0-local")]
    public async Task Pack_with_a_dev_or_local_version_appends_the_digest_of_the_unstamped_content(string version)
    {
        AddValidAddon();
        var unstamped = await AddonContentDigest.FromFolderAsync(folder.Source, Ct);

        Assert.Equal($"{version}.c{unstamped.Digest[..8]}", await PackVersionAsync(folder.Source, version, "v.snugaddon"));
    }

    [Theory]
    [InlineData("1.2.3")]
    [InlineData("0.1.0-edge.42")]
    [InlineData("0.1.0-dev.1")]
    public async Task Pack_keeps_every_other_version_as_given(string version)
    {
        AddValidAddon();

        Assert.Equal(version, await PackVersionAsync(folder.Source, version, "v.snugaddon"));
    }

    [Fact]
    public async Task Equal_content_in_another_folder_with_other_times_and_creation_order_gives_the_same_dev_version()
    {
        AddValidAddon();
        var copy = PathIn("copy/deeper");
        Directory.CreateDirectory(Path.Combine(copy, "translations"));
        foreach (var file in new[] { "translations/en.json", "Packed.dll", "addon.json" })
        {
            await File.WriteAllBytesAsync(Path.Combine(copy, file), await File.ReadAllBytesAsync(Path.Combine(folder.Source, file), Ct), Ct);
            File.SetLastWriteTimeUtc(Path.Combine(copy, file), new DateTime(2030, 5, 5, 0, 0, 0, DateTimeKind.Utc));
        }

        Assert.Equal(await PackVersionAsync(folder.Source, "0.1.0-dev", "a.snugaddon"), await PackVersionAsync(copy, "0.1.0-dev", "b.snugaddon"));
        Assert.Equal(await File.ReadAllBytesAsync(PathIn("a.snugaddon"), Ct), await File.ReadAllBytesAsync(PathIn("b.snugaddon"), Ct));
    }

    [Theory]
    [InlineData("Packed.dll", "other binary")]
    [InlineData("translations/de.json", "{}")]
    public async Task Other_content_gives_another_dev_version(string file, string content)
    {
        AddValidAddon();
        var before = await PackVersionAsync(folder.Source, "0.1.0-dev", "a.snugaddon");
        folder.Add(file, content);

        Assert.NotEqual(before, await PackVersionAsync(folder.Source, "0.1.0-dev", "b.snugaddon"));
    }

    [Fact]
    public async Task Pack_accepts_a_dev_version_that_has_64_characters_with_its_suffix()
    {
        AddValidAddon();

        var version = await PackVersionAsync(folder.Source, $"1.0.0-{new string('a', 45)}dev", "v.snugaddon");

        Assert.Equal(64, version.Length);
    }

    public static TheoryData<string> InvalidVersions => new()
    {
        "one",
        "dev",
        "1.2.3.4",
        "1.0.0-a_b",
        "1.0.0-a/../b",
        $"1.0.0-{new string('a', 59)}",
        $"1.0.0-{new string('a', 46)}dev",
    };

    [Theory]
    [MemberData(nameof(InvalidVersions))]
    public async Task Pack_with_a_version_the_install_would_refuse_is_64_without_writing(string version)
    {
        AddValidAddon();

        var (code, output, error) = await RunAsync("pack", folder.Source, "--key", WritePrivateKey(TestPackages.Key(1)),
            "--out", PathIn("x.snugaddon"), "--version", version);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Equal("", output);
        Assert.Contains("is not a semantic version of at most 64 characters", error, StringComparison.Ordinal);
        Assert.False(File.Exists(PathIn("x.snugaddon")));
    }

    [Fact]
    public async Task Pack_accepts_a_first_party_id()
    {
        folder.Add("addon.json", ValidManifest.Replace("org.example.packed", "snugshelf.fixture", StringComparison.Ordinal));
        folder.Add("Packed.dll", "binary");

        var (code, output, _) = await RunAsync("pack", folder.Source, "--key", WritePrivateKey(TestPackages.Key(1)), "--out", PathIn("fp.snugaddon"));

        Assert.Equal(ExitCodes.Ok, code);
        Assert.StartsWith("id: snugshelf.fixture" + Environment.NewLine, output, StringComparison.Ordinal);
    }

    public static TheoryData<string> InvalidManifests => new()
    {
        "not json",
        """{"id":"Org.Example","version":"1.0.0","contract":">=1.6 <2","entry":{"assembly":"Packed.dll","type":"T"},"names":{"en":"x"}}""",
        """{"id":"org.example.packed","version":"one","contract":">=1.6 <2","entry":{"assembly":"Packed.dll","type":"T"},"names":{"en":"x"}}""",
        """{"id":"org.example.packed","version":"1.0.0","contract":">=1.6 <2","entry":{"assembly":"Missing.dll","type":"T"},"names":{"en":"x"}}""",
        """{"id":"org.example.packed","version":"1.0.0","contract":">=1.6 <2","entry":{"assembly":"Packed.dll","type":"T"},"names":{}}""",
    };

    [Theory]
    [MemberData(nameof(InvalidManifests))]
    public async Task Pack_with_an_invalid_manifest_is_65_without_writing(string manifest)
    {
        folder.Add("addon.json", manifest);
        folder.Add("Packed.dll", "binary");

        var (code, output, _) = await RunAsync("pack", folder.Source, "--key", WritePrivateKey(TestPackages.Key(1)), "--out", PathIn("x.snugaddon"));

        Assert.Equal(ExitCodes.DataError, code);
        Assert.Equal("", output);
        Assert.False(File.Exists(PathIn("x.snugaddon")));
    }

    [Fact]
    public async Task Pack_without_a_manifest_is_65()
    {
        folder.Add("Packed.dll", "binary");

        var (code, _, _) = await RunAsync("pack", folder.Source, "--key", WritePrivateKey(TestPackages.Key(1)), "--out", PathIn("x.snugaddon"));

        Assert.Equal(ExitCodes.DataError, code);
        Assert.False(File.Exists(PathIn("x.snugaddon")));
    }

    [Fact]
    public async Task Pack_of_a_missing_folder_is_65()
    {
        var (code, _, _) = await RunAsync("pack", PathIn("nope"), "--key", WritePrivateKey(TestPackages.Key(1)), "--out", PathIn("x.snugaddon"));

        Assert.Equal(ExitCodes.DataError, code);
        Assert.False(File.Exists(PathIn("x.snugaddon")));
    }

    [Fact]
    public async Task Pack_of_a_folder_with_a_root_signature_file_is_65_without_writing()
    {
        AddValidAddon();
        folder.Add("signature.json", "{}");

        var (code, _, error) = await RunAsync("pack", folder.Source, "--key", WritePrivateKey(TestPackages.Key(1)), "--out", PathIn("x.snugaddon"));

        Assert.Equal(ExitCodes.DataError, code);
        Assert.False(File.Exists(PathIn("x.snugaddon")));
        Assert.Contains("signature.json", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pack_with_an_invalid_key_is_65_without_writing()
    {
        AddValidAddon();
        File.WriteAllText(PathIn("bad.private"), Rfc8032Key1Spki);

        var (code, _, _) = await RunAsync("pack", folder.Source, "--key", PathIn("bad.private"), "--out", PathIn("x.snugaddon"));

        Assert.Equal(ExitCodes.DataError, code);
        Assert.False(File.Exists(PathIn("x.snugaddon")));
    }

    [Fact]
    public async Task Pack_refuses_an_existing_output_with_73_and_keeps_it()
    {
        AddValidAddon();
        File.WriteAllText(PathIn("x.snugaddon"), "keep");

        var (code, _, _) = await RunAsync("pack", folder.Source, "--key", WritePrivateKey(TestPackages.Key(1)), "--out", PathIn("x.snugaddon"));

        Assert.Equal(ExitCodes.CannotCreate, code);
        Assert.Equal("keep", File.ReadAllText(PathIn("x.snugaddon")));
    }

    [Fact]
    public async Task Pack_into_the_addon_folder_is_64_without_writing()
    {
        AddValidAddon();

        var (code, _, _) = await RunAsync("pack", folder.Source, "--key", WritePrivateKey(TestPackages.Key(1)),
            "--out", Path.Combine(folder.Source, "self.snugaddon"));

        Assert.Equal(ExitCodes.Usage, code);
        Assert.False(File.Exists(Path.Combine(folder.Source, "self.snugaddon")));
    }

    [Fact]
    public async Task Pack_deletes_its_output_when_the_written_package_would_be_refused()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        AddValidAddon();
        folder.Add("back\\slash.txt", "a backslash is a valid Unix file name but no valid package path");

        var (code, _, error) = await RunAsync("pack", folder.Source, "--key", WritePrivateKey(TestPackages.Key(1)), "--out", PathIn("x.snugaddon"));

        Assert.Equal(ExitCodes.DataError, code);
        Assert.False(File.Exists(PathIn("x.snugaddon")));
        Assert.Contains("(path)", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fingerprint_of_rfc_8032_key_1_is_its_spki_hash()
    {
        File.WriteAllText(PathIn("rfc.pub"), Rfc8032Key1Spki + "\n");

        var (code, output, _) = await RunAsync("fingerprint", PathIn("rfc.pub"));

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Equal(Rfc8032Key1Fingerprint + Environment.NewLine, output);
    }

    [Theory]
    [InlineData("not a key")]
    [InlineData(null)]
    public async Task Fingerprint_of_an_invalid_or_missing_key_is_65(string? content)
    {
        if (content is not null)
        {
            File.WriteAllText(PathIn("bad.pub"), content);
        }

        var (code, output, _) = await RunAsync("fingerprint", PathIn("bad.pub"));

        Assert.Equal(ExitCodes.DataError, code);
        Assert.Equal("", output);
    }
}
