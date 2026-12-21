using System.Text.RegularExpressions;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Core and Data name the catalogue provider only through <c>TransitionalCatalogue.TmdbProviderId</c> (D166, criterion 2), so
/// the tmdb addon plan removes one constant. A source scan, because the constant inlines as a plain string in IL.
/// </summary>
public sealed partial class CatalogueLiterals
{
    private const string ConstantFile = "src/Snugshelf.Core/Catalogue/TransitionalCatalogue.cs";

    private static readonly string[] Scanned = ["src/Snugshelf.Core/", "src/Snugshelf.Data/"];

    [Fact]
    public void Core_and_data_name_the_catalogue_provider_only_through_the_constant()
    {
        var root = RepoPaths.Root;
        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (!InScope(relative))
                continue;
            violations.AddRange(Scan(File.ReadAllText(file)).Select(line => $"{relative}:{line}"));
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void The_constant_file_holds_the_literal()
    {
        Assert.Single(Scan(File.ReadAllText(Path.Combine(RepoPaths.Root, ConstantFile))));
    }

    [Fact]
    public void The_scan_reports_every_line_of_the_fixture()
    {
        var fixture = File.ReadAllText(Path.Combine(RepoPaths.Root, "tests", "Snugshelf.ArchitectureTests", "CatalogueLiterals.fixture.txt"));

        Assert.Equal([2, 3, 4, 5], Scan(fixture));
    }

    [Theory]
    [InlineData("src/Snugshelf.Core/Entities/Item.cs", true)]
    [InlineData("src/Snugshelf.Data/Social/RecommendationService.cs", true)]
    [InlineData(ConstantFile, false)]
    [InlineData("src/Snugshelf.Data.Postgres/Migrations/20261218000000_CatalogueIds.cs", false)]
    [InlineData("src/Snugshelf.Data/Migrations/Old.cs", false)]
    [InlineData("src/Snugshelf.Metadata/Discover/DiscoverTitles.cs", false)]
    [InlineData("src/Snugshelf.Core/obj/Debug/net10.0/Generated.cs", false)]
    public void The_scope_is_core_and_data_without_the_constant_migrations_and_build_output(string path, bool inScope)
    {
        Assert.Equal(inScope, InScope(path));
    }

    private static bool InScope(string relative) =>
        Scanned.Any(s => relative.StartsWith(s, StringComparison.Ordinal))
        && relative != ConstantFile
        && !relative.Contains("/Migrations/", StringComparison.Ordinal)
        && !relative.Contains("/bin/", StringComparison.Ordinal)
        && !relative.Contains("/obj/", StringComparison.Ordinal);

    internal static List<int> Scan(string text)
    {
        var lines = text.Split('\n');
        return [.. Enumerable.Range(0, lines.Length).Where(i => ProviderLiteral().IsMatch(lines[i])).Select(i => i + 1)];
    }

    [GeneratedRegex("""["']tmdb["']""")]
    private static partial Regex ProviderLiteral();
}
