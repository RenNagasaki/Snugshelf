using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Snugshelf.Core.Entities;
using Snugshelf.Integrations.Arr;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// The *arr code stays inside <c>Snugshelf.Integrations/Arr</c> (decisions 2 and 12 of plan <c>m8-ext-requests-managers</c>):
/// its types, its namespace and the literals <c>sonarr</c>, <c>radarr</c> and <c>snugshelf.arr</c> appear nowhere else in
/// <c>src</c> but in the module registration, the *arr endpoints and the <c>arrKind</c> mapping of the library API; and
/// <c>TransitionalCatalogue</c> serves only the *arr code (the import left it with decision 18 of <c>m8-ext-import-feeds</c>). Source scans, because constants inline as plain
/// strings in IL. <c>ArrOption</c> is an API record of <c>Core/Requests</c>, not a type of the *arr namespace.
/// </summary>
public sealed partial class ManagerLiterals
{
    private const string ArrNamespace = "Snugshelf.Integrations.Arr";

    private const string TransitionalCatalogueFile = "src/Snugshelf.Core/Catalogue/TransitionalCatalogue.cs";

    private static readonly string[] ArrAllowed =
    [
        "src/Snugshelf.Integrations/Arr/",
        "src/Snugshelf.Integrations/IntegrationsModule.cs",
        "src/Snugshelf.Server/Api/ArrEndpoints.cs",
        "src/Snugshelf.Server/Libraries/LibraryService.cs",
    ];

    private static readonly string[] TransitionalCatalogueAllowed = ["src/Snugshelf.Integrations/Arr/", TransitionalCatalogueFile];

    private static readonly Lazy<Regex> ArrTypes = new(() => TypePattern(ArrTypeNames()));

    [Fact]
    public void The_arr_types_namespace_and_literals_stay_inside_the_arr_code()
    {
        Assert.Empty(Violations(ArrInScope, ScanArr));
    }

    [Fact]
    public void Only_the_arr_code_uses_the_transitional_catalogue()
    {
        Assert.Empty(Violations(TransitionalCatalogueInScope, text => Lines(text, TransitionalCatalogueType())));
    }

    [Fact]
    public void The_type_list_is_every_top_level_type_of_the_arr_namespace()
    {
        var names = ArrTypeNames();

        Assert.Contains("ArrAddon", names);
        Assert.Contains("IArrClient", names);
        Assert.Contains("ArrResult", names);
        Assert.Contains("ArrSettingsJson", names);
        Assert.Contains("ArrHeldRules", names);
        Assert.DoesNotContain("ArrOption", names);
        Assert.All(names, n => Assert.Matches("^I?Arr[A-Z][A-Za-z0-9]*$", n));
    }

    [Fact]
    public void Core_keeps_only_the_options_record_with_an_arr_name()
    {
        var arrNamed = typeof(ExternalService).Assembly.GetTypes()
            .Where(t => !t.IsNested && ArrName().IsMatch(t.Name))
            .Select(t => t.Name)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Empty(arrNamed.Except(["ArrOption"]));
    }

    [Fact]
    public void The_scans_report_every_line_of_the_fixture()
    {
        var fixture = File.ReadAllText(Path.Combine(RepoPaths.Root, "tests", "Snugshelf.ArchitectureTests", "ManagerLiterals.fixture.txt"));

        Assert.Equal([2, 3, 4, 5, 6, 7, 8, 9], ScanArr(fixture));
        Assert.Equal([10, 11], Lines(fixture, TransitionalCatalogueType()));
    }

    [Theory]
    [InlineData("src/Snugshelf.Integrations/Requests/RequestService.cs", true)]
    [InlineData("src/Snugshelf.Integrations/Sync/RequestSyncRules.cs", true)]
    [InlineData("src/Snugshelf.Core/Entities/ExternalService.cs", true)]
    [InlineData("src/Snugshelf.Cleanup/Actions/DeleteViaManager/DeleteViaManagerAction.cs", true)]
    [InlineData("src/Snugshelf.Server/Api/RequestEndpoints.cs", true)]
    [InlineData("src/Snugshelf.Integrations/Arr/ArrRequestBackend.cs", false)]
    [InlineData("src/Snugshelf.Integrations/IntegrationsModule.cs", false)]
    [InlineData("src/Snugshelf.Server/Api/ArrEndpoints.cs", false)]
    [InlineData("src/Snugshelf.Server/Libraries/LibraryService.cs", false)]
    [InlineData("src/Snugshelf.Data.Postgres/Migrations/20261218164900_NeutralCoreTables.cs", false)]
    [InlineData("src/Snugshelf.Integrations/obj/Debug/net10.0/Generated.cs", false)]
    public void The_arr_scope_is_src_without_the_arr_code_and_migrations(string path, bool inScope)
    {
        Assert.Equal(inScope, ArrInScope(path));
    }

    [Theory]
    [InlineData("src/Snugshelf.Core/Catalogue/CatalogueId.cs", true)]
    [InlineData("src/Snugshelf.Integrations/Requests/HeldTitles.cs", true)]
    [InlineData("src/Snugshelf.Metadata/Discover/DiscoverTitles.cs", true)]
    [InlineData("src/Snugshelf.Server/Api/DiscoverEndpoints.cs", true)]
    [InlineData("src/Snugshelf.Import/Watchlists/WatchlistApplier.cs", true)]
    [InlineData("src/Snugshelf.Integrations/Arr/ArrHoldings.cs", false)]
    [InlineData(TransitionalCatalogueFile, false)]
    [InlineData("src/Snugshelf.Server/bin/Debug/net10.0/Generated.cs", false)]
    public void The_transitional_catalogue_scope_is_src_without_the_arr_code(string path, bool inScope)
    {
        Assert.Equal(inScope, TransitionalCatalogueInScope(path));
    }

    private static List<int> ScanArr(string text)
    {
        var lines = text.Split('\n');
        return
        [
            .. Enumerable.Range(0, lines.Length)
                .Where(i => ArrTypes.Value.IsMatch(lines[i]) || ArrNamespacePattern().IsMatch(lines[i]) || ArrLiteral().IsMatch(lines[i]))
                .Select(i => i + 1),
        ];
    }

    private static List<string> ArrTypeNames() =>
    [
        .. typeof(ArrAddon).Assembly.GetTypes()
            .Where(t => t.Namespace == ArrNamespace && !t.IsNested && t.GetCustomAttribute<CompilerGeneratedAttribute>() is null && !t.Name.Contains('<', StringComparison.Ordinal))
            .Select(t => t.Name.Split('`')[0])
            .Distinct()
            .Order(StringComparer.Ordinal),
    ];

    private static Regex TypePattern(IEnumerable<string> names) =>
        new($@"\b(?:{string.Join('|', names.OrderByDescending(n => n.Length).Select(Regex.Escape))})\b", RegexOptions.CultureInvariant);

    private static bool ArrInScope(string relative) =>
        Source(relative)
        && !relative.Contains("/Migrations/", StringComparison.Ordinal)
        && !ArrAllowed.Any(a => relative.StartsWith(a, StringComparison.Ordinal));

    private static bool TransitionalCatalogueInScope(string relative) =>
        Source(relative) && !TransitionalCatalogueAllowed.Any(a => relative.StartsWith(a, StringComparison.Ordinal));

    private static bool Source(string relative) =>
        relative.StartsWith("src/", StringComparison.Ordinal)
        && !relative.Contains("/bin/", StringComparison.Ordinal)
        && !relative.Contains("/obj/", StringComparison.Ordinal);

    private static List<string> Violations(Func<string, bool> inScope, Func<string, List<int>> scan)
    {
        var root = RepoPaths.Root;
        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (inScope(relative))
                violations.AddRange(scan(File.ReadAllText(file)).Select(line => $"{relative}:{line}"));
        }

        return violations;
    }

    private static List<int> Lines(string text, Regex pattern)
    {
        var lines = text.Split('\n');
        return [.. Enumerable.Range(0, lines.Length).Where(i => pattern.IsMatch(lines[i])).Select(i => i + 1)];
    }

    [GeneratedRegex(@"\bSnugshelf\.Integrations\.Arr\b")]
    private static partial Regex ArrNamespacePattern();

    [GeneratedRegex("""["'](?:sonarr|radarr|snugshelf\.arr)["']""")]
    private static partial Regex ArrLiteral();

    [GeneratedRegex(@"\bTransitionalCatalogue\b")]
    private static partial Regex TransitionalCatalogueType();

    [GeneratedRegex("^I?Arr[A-Z]")]
    private static partial Regex ArrName();
}
