using System.Text.RegularExpressions;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Core, Data, Metadata and Server spell the provider id <c>tmdb</c> as a literal only in the table of reserved provider ids
/// and in <c>TransitionalCatalogue</c> of the *arr code (D166, D169 (12)). A source scan, because constants inline as plain
/// strings in IL. Which files may name TMDB at all is the rule of <see cref="MetadataProviderMentions"/>.
/// </summary>
public sealed partial class CatalogueLiterals
{
    private const string ConstantFile = "src/Snugshelf.Core/Catalogue/TransitionalCatalogue.cs";

    private const string ReservedFile = "src/Snugshelf.Core/Metadata/Providers/ReservedProviders.cs";

    private static readonly string[] Scanned = ["src/Snugshelf.Core/", "src/Snugshelf.Data/", "src/Snugshelf.Metadata/", "src/Snugshelf.Server/"];

    [Fact]
    public void The_host_side_spells_the_provider_id_only_in_the_two_tables()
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
    public void Each_table_spells_the_literal_on_one_line()
    {
        Assert.Single(Scan(File.ReadAllText(Path.Combine(RepoPaths.Root, ConstantFile))));
        Assert.Single(Scan(File.ReadAllText(Path.Combine(RepoPaths.Root, ReservedFile))));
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
    [InlineData(ReservedFile, false)]
    [InlineData("src/Snugshelf.Core/Metadata/Providers/MetadataProviderRegistry.cs", true)]
    [InlineData("src/Snugshelf.Data.Postgres/Migrations/20261218000000_CatalogueIds.cs", false)]
    [InlineData("src/Snugshelf.Data/Migrations/Old.cs", false)]
    [InlineData("src/Snugshelf.Metadata/Discover/DiscoverTitles.cs", true)]
    [InlineData("src/Snugshelf.Server/Api/DiscoverEndpoints.cs", true)]
    [InlineData("src/Snugshelf.Integrations/Arr/ArrClient.cs", false)]
    [InlineData("src/Snugshelf.Addons.Tmdb/Catalogue/TmdbCatalogueProvider.cs", false)]
    [InlineData("src/Snugshelf.Server/obj/Debug/net10.0/Generated.cs", false)]
    [InlineData("src/Snugshelf.Core/obj/Debug/net10.0/Generated.cs", false)]
    public void The_scope_is_the_host_side_without_the_tables_migrations_and_build_output(string path, bool inScope)
    {
        Assert.Equal(inScope, InScope(path));
    }

    private static bool InScope(string relative) =>
        Scanned.Any(s => relative.StartsWith(s, StringComparison.Ordinal))
        && relative != ConstantFile
        && relative != ReservedFile
        && !relative.Contains("/Migrations/", StringComparison.Ordinal)
        && !relative.Contains("/bin/", StringComparison.Ordinal)
        && !relative.Contains("/obj/", StringComparison.Ordinal);

    private static List<int> Scan(string text)
    {
        var lines = text.Split('\n');
        return [.. Enumerable.Range(0, lines.Length).Where(i => ProviderLiteral().IsMatch(lines[i])).Select(i => i + 1)];
    }

    [GeneratedRegex("""["']tmdb["']""")]
    private static partial Regex ProviderLiteral();
}
