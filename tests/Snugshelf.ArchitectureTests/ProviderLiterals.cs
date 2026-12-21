using System.Text.RegularExpressions;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Metadata and Server reach TMDB only through the provider registries (D169 (12)): the literal provider id,
/// <c>TransitionalCatalogue</c> and the TMDB client stay inside the TMDB and NFO provider folders and the AniList mapping.
/// A source scan, because constants inline as plain strings in IL.
/// </summary>
public sealed partial class ProviderLiterals
{
    private static readonly string[] Scanned = ["src/Snugshelf.Metadata/", "src/Snugshelf.Server/"];

    private static readonly string[] LiteralAllowed =
        ["src/Snugshelf.Metadata/Providers/Tmdb/", "src/Snugshelf.Metadata/Providers/Nfo/", "src/Snugshelf.Metadata/Anime/"];

    private static readonly string[] ClientAllowed = ["src/Snugshelf.Metadata/Providers/Tmdb/", "src/Snugshelf.Metadata/Anime/"];

    [Fact]
    public void Metadata_and_server_name_tmdb_only_inside_the_provider_folders()
    {
        Assert.Empty(Violations(LiteralInScope, CatalogueLiterals.Scan));
    }

    [Fact]
    public void Metadata_and_server_never_use_the_transitional_catalogue()
    {
        Assert.Empty(Violations(InScope, text => Lines(text, TransitionalType())));
    }

    [Fact]
    public void Only_the_tmdb_provider_and_the_anilist_mapping_use_the_tmdb_client()
    {
        Assert.Empty(Violations(relative => !ClientAllowed.Any(a => relative.StartsWith(a, StringComparison.Ordinal)), text => Lines(text, ClientType())));
    }

    [Fact]
    public void The_scans_report_every_line_of_the_fixture()
    {
        var fixture = File.ReadAllText(Path.Combine(RepoPaths.Root, "tests", "Snugshelf.ArchitectureTests", "ProviderLiterals.fixture.txt"));

        Assert.Equal([2, 3], CatalogueLiterals.Scan(fixture));
        Assert.Equal([4, 5], Lines(fixture, TransitionalType()));
        Assert.Equal([6, 7], Lines(fixture, ClientType()));
    }

    [Theory]
    [InlineData("src/Snugshelf.Metadata/Discover/DiscoverTitles.cs", true)]
    [InlineData("src/Snugshelf.Server/Api/DiscoverEndpoints.cs", true)]
    [InlineData("src/Snugshelf.Metadata/Providers/Tmdb/TmdbCatalogueProvider.cs", false)]
    [InlineData("src/Snugshelf.Metadata/Providers/Nfo/NfoReader.cs", false)]
    [InlineData("src/Snugshelf.Metadata/Anime/AniListSeason.cs", false)]
    [InlineData("src/Snugshelf.Core/Catalogue/TransitionalCatalogue.cs", false)]
    [InlineData("src/Snugshelf.Server/obj/Debug/net10.0/Generated.cs", false)]
    public void The_literal_scope_is_metadata_and_server_without_the_provider_folders(string path, bool inScope)
    {
        Assert.Equal(inScope, LiteralInScope(path));
    }

    private static List<string> Violations(Func<string, bool> inScope, Func<string, List<int>> scan)
    {
        var root = RepoPaths.Root;
        var violations = new List<string>();
        foreach (var file in SourceFiles(root))
        {
            var relative = Relative(root, file);
            if (inScope(relative))
                violations.AddRange(scan(File.ReadAllText(file)).Select(line => $"{relative}:{line}"));
        }

        return violations;
    }

    private static IEnumerable<string> SourceFiles(string root) =>
        Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !Relative(root, f).Contains("/bin/", StringComparison.Ordinal) && !Relative(root, f).Contains("/obj/", StringComparison.Ordinal));

    private static string Relative(string root, string file) => Path.GetRelativePath(root, file).Replace('\\', '/');

    private static bool InScope(string relative) =>
        Scanned.Any(s => relative.StartsWith(s, StringComparison.Ordinal))
        && !relative.Contains("/bin/", StringComparison.Ordinal)
        && !relative.Contains("/obj/", StringComparison.Ordinal);

    private static bool LiteralInScope(string relative) =>
        InScope(relative) && !LiteralAllowed.Any(a => relative.StartsWith(a, StringComparison.Ordinal));

    private static List<int> Lines(string text, Regex pattern)
    {
        var lines = text.Split('\n');
        return [.. Enumerable.Range(0, lines.Length).Where(i => pattern.IsMatch(lines[i])).Select(i => i + 1)];
    }

    [GeneratedRegex(@"\bTransitionalCatalogue\b")]
    private static partial Regex TransitionalType();

    [GeneratedRegex(@"\bITmdbClientProvider\b")]
    private static partial Regex ClientType();
}
