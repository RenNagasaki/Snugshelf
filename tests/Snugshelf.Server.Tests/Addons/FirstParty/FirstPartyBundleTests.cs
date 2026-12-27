using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Server.Addons.FirstParty;
using Snugshelf.Server.Addons.Packages;
using Snugshelf.Server.Tests.Addons.Packages;

namespace Snugshelf.Server.Tests.Addons.FirstParty;

/// <summary>
/// Reading the first-party bundle (work package scope item 3, acceptance "Bundle reading"): empty, key only, packages
/// with their id, version and digest, the refusals that stop the start, and the skipped files with their reasons.
/// </summary>
public sealed class FirstPartyBundleTests : IDisposable
{
    private readonly BundleFolder _folder = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _folder.Dispose();

    private FirstPartyBundle Bundle() => new(_folder.Bundle, NullLogger<FirstPartyBundle>.Instance);

    [Fact]
    public async Task No_folder_is_an_empty_bundle()
    {
        var contents = await new FirstPartyBundle(Path.Combine(_folder.Root, "absent"), NullLogger<FirstPartyBundle>.Instance).ReadAsync(Ct);

        Assert.Same(FirstPartyBundleContents.Empty, contents);
        Assert.Equal(((PublisherKey?)null, 0, 0), (contents.Key, contents.Packages.Count, contents.Invalid.Count));
    }

    [Fact]
    public async Task A_folder_without_packages_and_key_is_an_empty_bundle()
    {
        Directory.CreateDirectory(_folder.Bundle);
        File.WriteAllText(Path.Combine(_folder.Bundle, "README.txt"), "not a package");

        var contents = await Bundle().ReadAsync(Ct);

        Assert.Same(FirstPartyBundleContents.Empty, contents);
    }

    [Fact]
    public async Task A_key_without_packages_is_a_valid_bundle_without_packages()
    {
        _folder.WriteKey(BundleFolder.KeyOne);

        var contents = await Bundle().ReadAsync(Ct);

        Assert.Equal(TestPackages.TrustedKey(BundleFolder.KeyOne).Fingerprint, contents.Key!.Fingerprint);
        Assert.Empty(contents.Packages);
        Assert.Empty(contents.Invalid);
    }

    [Fact]
    public async Task Packages_without_a_key_refuse_the_bundle_naming_the_key_file()
    {
        _folder.WritePackage("fixture.snugaddon", "snugshelf.fixture", "1.0.0");

        var refused = await Assert.ThrowsAsync<FirstPartyBundleException>(() => Bundle().ReadAsync(Ct));

        Assert.Equal(Path.Combine(_folder.Bundle, FirstPartyBundle.KeyFile), refused.File);
        Assert.Contains(FirstPartyBundle.KeyFile, refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_unparsable_key_refuses_the_bundle_with_or_without_packages(bool withPackage)
    {
        Directory.CreateDirectory(_folder.Bundle);
        File.WriteAllText(Path.Combine(_folder.Bundle, FirstPartyBundle.KeyFile), "not a key");
        if (withPackage)
            _folder.WritePackage("fixture.snugaddon", "snugshelf.fixture", "1.0.0");

        var refused = await Assert.ThrowsAsync<FirstPartyBundleException>(() => Bundle().ReadAsync(Ct));

        Assert.Equal(Path.Combine(_folder.Bundle, FirstPartyBundle.KeyFile), refused.File);
    }

    [Fact]
    public async Task Valid_packages_are_listed_in_ordinal_file_order_with_id_version_and_content_digest()
    {
        _folder.WriteKey(BundleFolder.KeyOne);
        var second = _folder.WritePackage("b.snugaddon", "snugshelf.second", "2.0.0-beta.1");
        var first = _folder.WritePackage("A.snugaddon", "snugshelf.first", "1.0.0");
        File.WriteAllText(Path.Combine(_folder.Bundle, "ignored.zip"), "other file");

        var contents = await Bundle().ReadAsync(Ct);

        Assert.Equal(
            [
                new FirstPartyPackage("A.snugaddon", Path.Combine(_folder.Bundle, "A.snugaddon"), "snugshelf.first", "1.0.0", first),
                new FirstPartyPackage("b.snugaddon", Path.Combine(_folder.Bundle, "b.snugaddon"), "snugshelf.second", "2.0.0-beta.1", second),
            ],
            contents.Packages);
        Assert.Empty(contents.Invalid);
        Assert.Equal("snugshelf.second", contents.Find("snugshelf.second")!.AddonId);
        Assert.Null(contents.Find("snugshelf.third"));
        Assert.Equal((true, false), (contents.Names("snugshelf.first"), contents.Names("snugshelf.third")));
    }

    [Fact]
    public async Task Packages_of_one_id_are_all_skipped_and_the_id_stays_named()
    {
        _folder.WriteKey(BundleFolder.KeyOne);
        _folder.WritePackage("one.snugaddon", "snugshelf.fixture", "1.0.0");
        _folder.WritePackage("two.snugaddon", "snugshelf.fixture", "1.1.0");
        var other = _folder.WritePackage("zzz.snugaddon", "snugshelf.other", "1.0.0");

        var contents = await Bundle().ReadAsync(Ct);

        var reason = "The id 'snugshelf.fixture' appears in more than one bundled package (one.snugaddon, two.snugaddon).";
        Assert.Equal(
            [new FirstPartyInvalidFile("one.snugaddon", "snugshelf.fixture", reason), new FirstPartyInvalidFile("two.snugaddon", "snugshelf.fixture", reason)],
            contents.Invalid);
        Assert.Equal(("snugshelf.other", other), (Assert.Single(contents.Packages).AddonId, contents.Packages[0].ContentDigest));
        Assert.Null(contents.Find("snugshelf.fixture"));
        Assert.True(contents.Names("snugshelf.fixture"));
    }

    [Fact]
    public async Task A_package_outside_the_first_party_prefix_is_skipped()
    {
        _folder.WriteKey(BundleFolder.KeyOne);
        _folder.WritePackage("third.snugaddon", "org.example.third", "1.0.0");

        var contents = await Bundle().ReadAsync(Ct);

        Assert.Empty(contents.Packages);
        Assert.Equal(
            new FirstPartyInvalidFile("third.snugaddon", "org.example.third",
                "The id 'org.example.third' does not use the prefix 'snugshelf.' of first-party addons."),
            Assert.Single(contents.Invalid));
    }

    [Fact]
    public async Task Unreadable_files_are_skipped_with_their_reason_and_name_an_id_only_when_the_manifest_reads()
    {
        _folder.WriteKey(BundleFolder.KeyOne);
        Directory.CreateDirectory(_folder.Bundle);
        File.WriteAllText(Path.Combine(_folder.Bundle, "a-not-zip.snugaddon"), "plain text");
        _folder.WritePackage("b-no-manifest.snugaddon", "snugshelf.nomanifest", "1.0.0", new TestPackageOptions { OmitManifest = true });
        _folder.WriteRawManifestPackage("c-bad-json.snugaddon", "{ not json");
        _folder.WriteRawManifestPackage("d-bad-version.snugaddon", """{"id":"snugshelf.badversion","version":"one"}""");
        _folder.WriteRawManifestPackage("e-bad-id.snugaddon", """{"id":"Snugshelf.Upper","version":"1.0.0"}""");
        var valid = _folder.WritePackage("f-valid.snugaddon", "snugshelf.valid", "1.0.0");

        var contents = await Bundle().ReadAsync(Ct);

        Assert.Equal(("snugshelf.valid", valid), (Assert.Single(contents.Packages).AddonId, contents.Packages[0].ContentDigest));
        Assert.Equal(
            ["a-not-zip.snugaddon", "b-no-manifest.snugaddon", "c-bad-json.snugaddon", "d-bad-version.snugaddon", "e-bad-id.snugaddon"],
            contents.Invalid.Select(f => f.FileName));
        Assert.Equal([null, null, null, "snugshelf.badversion", null], contents.Invalid.Select(f => f.AddonId));
        Assert.StartsWith("The file is not a package with an addon.json: ", contents.Invalid[0].Reason, StringComparison.Ordinal);
        Assert.Equal("The file is not a package with an addon.json: The package has no addon.json.", contents.Invalid[1].Reason);
        Assert.StartsWith("addon.json is not valid JSON: ", contents.Invalid[2].Reason, StringComparison.Ordinal);
        Assert.Equal("addon.json has no valid semantic version.", contents.Invalid[3].Reason);
        Assert.Equal("addon.json has no valid id.", contents.Invalid[4].Reason);
        Assert.True(contents.Names("snugshelf.badversion"));
    }

    [Fact]
    public async Task A_package_whose_manifest_breaks_another_install_rule_is_skipped_and_its_id_stays_named()
    {
        _folder.WriteKey(BundleFolder.KeyOne);
        const string entry = ""","entry":{"assembly":"Fixture.dll","type":"Fixture.Addon"}""";
        _folder.WriteRawManifestPackage("a-no-english-name.snugaddon",
            """{"id":"snugshelf.noname","version":"1.0.0","contract":">=1.0 <2" """ + entry + ""","names":{"de":"Nur Deutsch"}}""");
        _folder.WriteRawManifestPackage("b-no-contract.snugaddon",
            """{"id":"snugshelf.nocontract","version":"1.0.0" """ + entry + ""","names":{"en":"Fixture"}}""");
        _folder.WriteRawManifestPackage("c-assembly-absent.snugaddon",
            """{"id":"snugshelf.noassembly","version":"1.0.0","contract":">=1.0 <2","entry":{"assembly":"Absent.dll","type":"Fixture.Addon"},"names":{"en":"Fixture"}}""");
        _folder.WriteRawManifestPackage("d-valid.snugaddon",
            """{"id":"snugshelf.valid","version":"1.0.0","contract":">=1.0 <2" """ + entry + ""","names":{"en":"Fixture"}}""");

        var contents = await Bundle().ReadAsync(Ct);

        Assert.Equal("snugshelf.valid", Assert.Single(contents.Packages).AddonId);
        Assert.Equal(
            [
                new FirstPartyInvalidFile("a-no-english-name.snugaddon", "snugshelf.noname", "Invalid manifest: names.en is missing."),
                new FirstPartyInvalidFile("b-no-contract.snugaddon", "snugshelf.nocontract", "Invalid manifest: contract is missing or not a text."),
                new FirstPartyInvalidFile("c-assembly-absent.snugaddon", "snugshelf.noassembly",
                    "Invalid manifest: entry.assembly 'Absent.dll' is not in the addon folder."),
            ],
            contents.Invalid);
        Assert.Equal((true, true, true), (contents.Names("snugshelf.noname"), contents.Names("snugshelf.nocontract"), contents.Names("snugshelf.noassembly")));
        Assert.Null(contents.Find("snugshelf.noname"));
    }

    [Fact]
    public async Task The_bundle_is_read_once_and_later_reads_answer_the_same_contents()
    {
        _folder.WriteKey(BundleFolder.KeyOne);
        _folder.WritePackage("fixture.snugaddon", "snugshelf.fixture", "1.0.0");
        var bundle = Bundle();
        var first = await bundle.ReadAsync(Ct);

        File.Delete(Path.Combine(_folder.Bundle, "fixture.snugaddon"));
        var second = await bundle.ReadAsync(Ct);

        Assert.Same(first, second);
        Assert.Equal("snugshelf.fixture", Assert.Single(second.Packages).AddonId);
    }

    [Fact]
    public void The_default_root_is_the_first_party_folder_next_to_the_server_assembly()
    {
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "addons", "first-party"), FirstPartyBundle.DefaultRoot);
    }
}
