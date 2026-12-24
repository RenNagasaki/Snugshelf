using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Http;
using Snugshelf.Server.Addons.Loading;

namespace Snugshelf.Server.Tests.Addons;

/// <summary>
/// The pure rules of the loader (plan <c>m8-addon-loader</c> T4): version precedence and contract ranges, the request
/// language, the next timer run after a clock jump and the manifest rules a host test cannot reach (the folder name
/// comes from the state row there).
/// </summary>
public sealed class AddonLoadingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "snugshelf-addon-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Theory]
    [InlineData("1", "1.0.0")]
    [InlineData("1.2", "1.2.0")]
    [InlineData("1.2.3", "1.2.3")]
    [InlineData("0.1.0-dev", "0.1.0-dev")]
    [InlineData("1.2.3+build.7", "1.2.3")]
    public void A_version_parses_with_missing_parts_as_zero_and_without_build_metadata(string text, string expected)
    {
        Assert.True(SemanticVersion.TryParse(text, out var version));
        Assert.Equal(expected, version.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1.2.3.4")]
    [InlineData("1..2")]
    [InlineData("v1.2")]
    [InlineData("1.2-")]
    [InlineData("-1.2")]
    [InlineData("1.x")]
    public void An_invalid_version_does_not_parse(string? text) => Assert.False(SemanticVersion.TryParse(text, out _));

    [Theory]
    [InlineData("0.1.0-dev", "0.1.0", -1)]
    [InlineData("0.1.0-alpha", "0.1.0-beta", -1)]
    [InlineData("1.0", "1.0.0", 0)]
    [InlineData("1.10.0", "1.9.0", 1)]
    [InlineData("2.0.0", "10.0.0", -1)]
    public void Versions_order_by_semver_precedence(string left, string right, int sign)
    {
        SemanticVersion.TryParse(left, out var a);
        SemanticVersion.TryParse(right, out var b);
        Assert.Equal(sign, Math.Sign(a.CompareTo(b)));
    }

    [Theory]
    [InlineData(">=1.0 <2", "1.0.0", true)]
    [InlineData(">=1.0 <2", "1.9.9", true)]
    [InlineData(">=1.0 <2", "2.0.0", false)]
    [InlineData(">=1.0 <2", "0.9.0", false)]
    [InlineData(">=1.1", "1.0.0", false)]
    [InlineData("<1.1", "1.0.5", true)]
    public void A_contract_range_includes_its_lower_and_excludes_its_upper_bound(string range, string version, bool contained)
    {
        Assert.True(ContractRange.TryParse(range, out var parsed));
        SemanticVersion.TryParse(version, out var parsedVersion);
        Assert.Equal(contained, parsed.Contains(parsedVersion));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1.0")]
    [InlineData(">=1")]
    [InlineData(">=2.0 <1")]
    [InlineData(">=1.0 >=1.1")]
    [InlineData("<=2.0")]
    [InlineData(">=1.0-dev")]
    [InlineData("^1.0")]
    public void An_invalid_contract_range_does_not_parse(string range) => Assert.False(ContractRange.TryParse(range, out _));

    [Theory]
    [InlineData(null, "en")]
    [InlineData("", "en")]
    [InlineData("de-DE,de;q=0.9,en;q=0.5", "de")]
    [InlineData("fr-FR,de;q=0.4,en;q=0.8", "en")]
    [InlineData("de;q=0,en;q=0.1", "en")]
    [InlineData("DE", "de")]
    [InlineData("fr", "en")]
    [InlineData(";;;", "en")]
    public void The_request_language_is_the_best_known_language_by_quality(string? header, string expected) =>
        Assert.Equal(expected, RequestLanguage.From(header));

    [Fact]
    public void The_next_timer_run_follows_the_interval_and_skips_missed_runs_after_a_clock_jump()
    {
        var due = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
        var interval = TimeSpan.FromMinutes(5);

        Assert.Equal(due.AddMinutes(5), AddonTimers.NextRun(due, due.AddSeconds(1), interval));
        Assert.Equal(due.AddHours(3).AddMinutes(5), AddonTimers.NextRun(due, due.AddHours(3), interval));
        Assert.Equal(due.AddMinutes(10), AddonTimers.NextRun(due, due.AddMinutes(5), interval));
    }

    [Fact]
    public void A_manifest_in_a_folder_of_another_name_is_refused()
    {
        var folder = Folder("org.example.elsewhere", "1.0.0");

        var refused = Assert.Throws<AddonManifestException>(() => AddonManifestParser.Parse(Manifest("org.example.addon"), "org.example.addon", "1.0.0", folder));

        Assert.Equal("id 'org.example.addon' differs from its folder name 'org.example.elsewhere'.", refused.Reason);
    }

    [Fact]
    public void A_manifest_in_its_folder_parses()
    {
        var folder = Folder("org.example.addon", "1.0.0");

        var manifest = AddonManifestParser.Parse(Manifest("org.example.addon"), "org.example.addon", "1.0.0", folder);

        Assert.Equal(("org.example.addon", "1.0.0", "Example.Addon.dll", "Example.Addon.Entry"), (manifest.Id, manifest.Version, manifest.EntryAssembly, manifest.EntryType));
    }

    [Theory]
    [InlineData("publisher", 200, true)]
    [InlineData("publisher", 201, false)]
    [InlineData("license", 64, true)]
    [InlineData("license", 65, false)]
    public void Publisher_and_license_fit_their_columns(string field, int length, bool valid)
    {
        var folder = Folder("org.example.addon", "1.0.0");
        var json = Manifest("org.example.addon").Replace("\"license\": \"MIT\"", $"\"{field}\": \"{new string('a', length)}\"", StringComparison.Ordinal);

        var refused = Record.Exception(() => AddonManifestParser.Parse(json, "org.example.addon", "1.0.0", folder));

        if (valid)
            Assert.Null(refused);
        else
            Assert.Equal($"{field} is longer than {length - 1} characters.", Assert.IsType<AddonManifestException>(refused).Reason);
    }

    [Theory]
    [InlineData(3991, true)]
    [InlineData(3992, false)]
    public void Names_fit_their_column_as_stored_json(int englishLength, bool valid)
    {
        var folder = Folder("org.example.addon", "1.0.0");
        // {"en":"<text>"} adds 9 characters to the text.
        var json = Manifest("org.example.addon").Replace("\"en\": \"Example\"", $"\"en\": \"{new string('a', englishLength)}\"", StringComparison.Ordinal);

        var refused = Record.Exception(() => AddonManifestParser.Parse(json, "org.example.addon", "1.0.0", folder));

        if (valid)
            Assert.Null(refused);
        else
            Assert.Equal("names is longer than 4000 characters as stored JSON.", Assert.IsType<AddonManifestException>(refused).Reason);
    }

    [Theory]
    [InlineData(15987, false, true)]
    [InlineData(15988, false, false)]
    [InlineData(15987, true, true)]
    [InlineData(15988, true, false)]
    public void Contributes_fit_their_column_as_stored_json(int entryLength, bool forInstall, bool valid)
    {
        var folder = Folder("org.example.addon", "1.0.0");
        // {"jobs":["<text>"]} adds 13 characters to the text: 15987 stores 16000 characters.
        var json = Manifest("org.example.addon").Replace("\"license\": \"MIT\"",
            $"\"license\": \"MIT\", \"contributes\": {{ \"jobs\": [\"{new string('a', entryLength)}\"] }}", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(folder, AddonManifest.FileName), json);

        var refused = Record.Exception(() => forInstall
            ? AddonManifestParser.ReadForInstall(folder)
            : AddonManifestParser.Read(folder, "org.example.addon", "1.0.0"));

        if (valid)
            Assert.Null(refused);
        else
            Assert.Equal(("contributes is longer than 16000 characters.", true),
                (Assert.IsType<AddonManifestException>(refused).Reason, ((AddonManifestException)refused).ContributesTooLong));
    }

    [Theory]
    [InlineData("org.example.addon", true)]
    [InlineData("org.example-2.addon_x", false)]
    [InlineData("org.example2.addon", true)]
    [InlineData("example", false)]
    [InlineData("Org.Example.Addon", false)]
    [InlineData("org..example", false)]
    [InlineData("org.example.", false)]
    [InlineData("org-x.example", false)]
    [InlineData("org.example-two", true)]
    [InlineData("", false)]
    public void The_id_is_a_lowercase_reverse_dns_name(string id, bool valid) => Assert.Equal(valid, AddonManifestParser.IsValidId(id));

    private string Folder(string id, string version)
    {
        var folder = Path.Combine(_root, id, version);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "Example.Addon.dll"), []);
        return folder;
    }

    private static string Manifest(string id) => $$"""
        {
          "id": "{{id}}",
          "version": "1.0.0",
          "contract": ">=1.0 <2",
          "entry": { "assembly": "Example.Addon.dll", "type": "Example.Addon.Entry" },
          "names": { "en": "Example" },
          "license": "MIT"
        }
        """;
}
