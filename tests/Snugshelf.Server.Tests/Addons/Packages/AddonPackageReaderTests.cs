using System.Text;
using Snugshelf.Server.Addons.Packages;

namespace Snugshelf.Server.Tests.Addons.Packages;

public sealed class AddonPackageReaderTests
{
    private static readonly AddonPackageLimits Limits = AddonPackageLimits.ForMaxPackageMiB(1);

    [Fact]
    public async Task Extracts_every_file_with_hashes_manifest_and_signature()
    {
        using var folder = PackageFolder.Golden();
        var bytes = TestPackages.Build(folder.Source, new TestPackageOptions
        {
            ManifestVersion = "2.0.0",
            SigningKey = TestPackages.Key(1),
        });

        var result = await AddonPackageReader.ExtractAsync(
            new MemoryStream(bytes), folder.Staging, Limits, TestContext.Current.CancellationToken);

        var extracted = Assert.IsType<AddonPackageExtracted>(result);
        const string manifest = """{"id":"org.example.golden","version":"2.0.0"}""";
        Assert.Equal(manifest, Encoding.UTF8.GetString(extracted.Manifest));
        Assert.Equal(manifest, File.ReadAllText(Path.Combine(folder.Staging, "addon.json")));
        Assert.Equal("golden", File.ReadAllText(Path.Combine(folder.Staging, "lib", "Golden.dll")));
        Assert.Equal(
            new[] { "addon.json", "lib/Golden.dll", "signature.json" },
            extracted.Files.Select(f => f.Path).Order(StringComparer.Ordinal));
        var dll = extracted.Files.Single(f => f.Path == "lib/Golden.dll");
        Assert.Equal("dd56de4137951d9c92681b03416ec15f886b4482a27e3a517d32f085244cbe5d", dll.Sha256);
        Assert.Equal(6, dll.Size);
        Assert.Equal(File.ReadAllBytes(Path.Combine(folder.Staging, "signature.json")), extracted.SignatureJson);
        Assert.DoesNotContain("signature.json", extracted.Content.SignedText);
    }

    [Fact]
    public async Task Unsigned_package_has_no_signature_bytes()
    {
        using var folder = PackageFolder.Golden();

        var result = await AddonPackageReader.ExtractAsync(
            new MemoryStream(TestPackages.Build(folder.Source)), folder.Staging, Limits, TestContext.Current.CancellationToken);

        Assert.Null(Assert.IsType<AddonPackageExtracted>(result).SignatureJson);
    }

    public static TheoryData<string, string> MaliciousEntries => new()
    {
        { "../evil.dll", "path" },
        { "lib/../../evil.dll", "path" },
        { "/etc/evil", "path" },
        { "lib\\evil.dll", "path" },
        { "C:/evil.dll", "path" },
        { "c:evil.dll", "path" },
        { "lib//evil.dll", "path" },
        { "./evil.dll", "path" },
        { "LIB/golden.DLL", "duplicate" },
        { "lib/Golden.dll", "duplicate" },
        { "addon.json/x", "duplicate" },
        { "Lib", "duplicate" },
    };

    [Theory]
    [MemberData(nameof(MaliciousEntries))]
    public async Task Refuses_unsafe_and_duplicate_paths_without_writing(string path, string reason)
    {
        using var folder = PackageFolder.Golden();
        var bytes = TestPackages.Build(folder.Source, new TestPackageOptions
        {
            ExtraEntries = [TestPackageEntry.File(path, "x")],
        });

        var result = await AddonPackageReader.ExtractAsync(
            new MemoryStream(bytes), folder.Staging, Limits, TestContext.Current.CancellationToken);

        Assert.Equal(reason, Assert.IsType<AddonPackageRefused>(result).Reason);
        Assert.False(Directory.Exists(folder.Staging));
        Assert.False(File.Exists(Path.Combine(folder.Root, "evil.dll")));
    }

    [Fact]
    public async Task Refuses_a_link_entry()
    {
        using var folder = PackageFolder.Golden();
        var bytes = TestPackages.Build(folder.Source, new TestPackageOptions
        {
            ExtraEntries = [TestPackageEntry.Link("lib/passwd", "/etc/passwd")],
        });

        var result = await AddonPackageReader.ExtractAsync(
            new MemoryStream(bytes), folder.Staging, Limits, TestContext.Current.CancellationToken);

        Assert.Equal("link", Assert.IsType<AddonPackageRefused>(result).Reason);
    }

    [Fact]
    public async Task Refuses_a_windows_reparse_point_entry()
    {
        using var folder = PackageFolder.Golden();
        var bytes = TestPackages.Build(folder.Source, new TestPackageOptions
        {
            ExtraEntries = [new TestPackageEntry("lib/junction", [], 0x400)],
        });

        var result = await AddonPackageReader.ExtractAsync(
            new MemoryStream(bytes), folder.Staging, Limits, TestContext.Current.CancellationToken);

        Assert.Equal("link", Assert.IsType<AddonPackageRefused>(result).Reason);
    }

    [Fact]
    public async Task Accepts_regular_unix_file_attributes()
    {
        using var folder = PackageFolder.Golden();
        var bytes = TestPackages.Build(folder.Source, new TestPackageOptions
        {
            ExtraEntries = [new TestPackageEntry("lib/run.sh", [1], 0x81ED << 16)],
        });

        var result = await AddonPackageReader.ExtractAsync(
            new MemoryStream(bytes), folder.Staging, Limits, TestContext.Current.CancellationToken);

        Assert.Contains(Assert.IsType<AddonPackageExtracted>(result).Files, f => f.Path == "lib/run.sh" && f.Size == 1);
    }

    [Fact]
    public async Task Entry_count_limit_is_inclusive()
    {
        var ct = TestContext.Current.CancellationToken;
        using var folder = PackageFolder.Golden();
        var bytes = TestPackages.Build(folder.Source, new TestPackageOptions
        {
            ExtraEntries = [TestPackageEntry.File("lib/b.dll", "b")],
        });

        var atLimit = await AddonPackageReader.ExtractAsync(
            new MemoryStream(bytes), Path.Combine(folder.Root, "a"), Limits with { MaxEntries = 3 }, ct);
        var overLimit = await AddonPackageReader.ExtractAsync(
            new MemoryStream(bytes), Path.Combine(folder.Root, "b"), Limits with { MaxEntries = 2 }, ct);

        Assert.Equal(3, Assert.IsType<AddonPackageExtracted>(atLimit).Files.Count);
        Assert.Equal("entries", Assert.IsType<AddonPackageRefused>(overLimit).Reason);
    }

    [Fact]
    public void Default_limits_follow_the_package_size()
    {
        var limits = AddonPackageLimits.ForMaxPackageMiB(100);

        Assert.Equal(419_430_400, limits.MaxExtractedBytes);
        Assert.Equal(10000, limits.MaxEntries);
    }

    [Fact]
    public async Task Extracted_size_is_counted_while_streaming()
    {
        var ct = TestContext.Current.CancellationToken;
        using var folder = PackageFolder.Golden();
        var manifestSize = Encoding.UTF8.GetByteCount(PackageFolder.GoldenManifest);
        var bytes = TestPackages.Build(folder.Source, new TestPackageOptions
        {
            ExtraEntries = [TestPackageEntry.Oversize("lib/big.bin", 200_000)],
        });
        long total = manifestSize + 6 + 200_000;

        var atLimit = await AddonPackageReader.ExtractAsync(
            new MemoryStream(bytes), Path.Combine(folder.Root, "a"), new AddonPackageLimits(total), ct);
        var overLimit = await AddonPackageReader.ExtractAsync(
            new MemoryStream(bytes), Path.Combine(folder.Root, "b"), new AddonPackageLimits(total - 1), ct);

        Assert.IsType<AddonPackageExtracted>(atLimit);
        Assert.True(bytes.Length < 2000);
        Assert.Equal("extracted_size", Assert.IsType<AddonPackageRefused>(overLimit).Reason);
        Assert.False(Directory.Exists(Path.Combine(folder.Root, "b")));
    }

    [Fact]
    public async Task Refuses_a_package_without_manifest()
    {
        using var folder = PackageFolder.Golden();
        folder.Add("sub/addon.json", PackageFolder.GoldenManifest);
        var bytes = TestPackages.Build(folder.Source, new TestPackageOptions { OmitManifest = true });

        var result = await AddonPackageReader.ExtractAsync(
            new MemoryStream(bytes), folder.Staging, Limits, TestContext.Current.CancellationToken);

        Assert.Equal("manifest_missing", Assert.IsType<AddonPackageRefused>(result).Reason);
    }

    [Fact]
    public async Task Refuses_a_file_that_is_no_zip()
    {
        using var folder = new PackageFolder();

        var result = await AddonPackageReader.ExtractAsync(
            new MemoryStream(Encoding.UTF8.GetBytes("not a zip archive")), folder.Staging, Limits,
            TestContext.Current.CancellationToken);

        Assert.Equal("archive", Assert.IsType<AddonPackageRefused>(result).Reason);
    }

    [Fact]
    public async Task A_non_empty_staging_folder_is_never_used()
    {
        using var folder = PackageFolder.Golden();
        Directory.CreateDirectory(folder.Staging);
        File.WriteAllText(Path.Combine(folder.Staging, "keep.txt"), "keep");

        await Assert.ThrowsAsync<IOException>(() => AddonPackageReader.ExtractAsync(
            new MemoryStream(TestPackages.Build(folder.Source)), folder.Staging, Limits,
            TestContext.Current.CancellationToken));

        Assert.Equal("keep", File.ReadAllText(Path.Combine(folder.Staging, "keep.txt")));
    }
}
