using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Snugshelf.Import.Plex;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// The Plex code stays inside <c>Snugshelf.Import/Plex</c> (decision 18 of plan <c>m8-ext-import-feeds</c>): the literal
/// <c>plex</c>, the namespace <c>Snugshelf.Import.Plex</c> and every <c>Plex*</c> identifier appear nowhere else in
/// <c>src</c> but in the module registration and the exceptions that wait for the first-party plan. Source scans, because
/// constants inline as plain strings in IL.
/// </summary>
public sealed partial class ImportLiterals
{
    private const string PlexNamespace = "Snugshelf.Import.Plex";

    private static readonly string[] PlexAllowed =
    [
        "src/Snugshelf.Import/Plex/",
        "src/Snugshelf.Import/ImportModule.cs",
        "src/Snugshelf.Import/Sources/ImportSourceConnections.cs",
        "src/Snugshelf.Server/Views/Routes/Other/SettingsSelfImportViewRoute.cs",
    ];

    private static readonly Dictionary<string, string[]> AllowedIdentifiers = new(StringComparer.Ordinal)
    {
        ["src/Snugshelf.Core/Configuration/SnugshelfSettings.cs"] = ["PlexImportSettings"],
        ["src/Snugshelf.Core/Entities/ServerSettings.cs"] = ["PlexClientIdentifier", "MaxPlexClientIdentifierLength"],
        ["src/Snugshelf.Data/Configurations/ServerSettingsConfiguration.cs"] = ["PlexClientIdentifier", "MaxPlexClientIdentifierLength"],
        ["src/Snugshelf.Server/Views/Routes/Other/WebUiPages.cs"] = ["PlexSelfImport"],
    };

    [Fact]
    public void The_plex_literal_namespace_and_identifiers_stay_inside_the_plex_code()
    {
        var root = RepoPaths.Root;
        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (InScope(relative))
                violations.AddRange(Scan(File.ReadAllText(file), Allowed(relative)).Select(line => $"{relative}:{line}"));
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void The_scan_reports_every_line_of_the_fixture()
    {
        var fixture = File.ReadAllText(Path.Combine(RepoPaths.Root, "tests", "Snugshelf.ArchitectureTests", "ImportLiterals.fixture.txt"));

        Assert.Equal([2, 3, 4, 5, 6, 7, 8, 9, 10], Scan(fixture, []));
    }

    [Fact]
    public void An_allowed_identifier_exempts_only_itself()
    {
        const string Sample = """
            public string? PlexClientIdentifier { get; set; }
            public const int MaxPlexClientIdentifierLength = 100;
            public string? PlexClientIdentifier => PlexSource.Name;
            var type = "plex"; var id = PlexClientIdentifier;
            """;

        Assert.Equal([3, 4], Scan(Sample, Allowed("src/Snugshelf.Core/Entities/ServerSettings.cs")));
        Assert.Equal([1, 2, 3, 4], Scan(Sample, Allowed("src/Snugshelf.Core/Entities/Import.cs")));
    }

    [Fact]
    public void Every_top_level_type_of_the_plex_namespace_is_a_plex_identifier()
    {
        var names = typeof(PlexSource).Assembly.GetTypes()
            .Where(t => t.Namespace == PlexNamespace && !t.IsNested && t.GetCustomAttribute<CompilerGeneratedAttribute>() is null && !t.Name.Contains('<', StringComparison.Ordinal))
            .Select(t => t.Name.Split('`')[0])
            .Distinct()
            .ToList();

        Assert.Contains("PlexSource", names);
        Assert.Contains("PlexImportSource", names);
        Assert.Contains("PlexClient", names);
        Assert.All(names, n => Assert.Matches("^I?Plex[A-Z0-9_]", n));
    }

    [Theory]
    [InlineData("src/Snugshelf.Import/Sources/ImportSourceService.cs", true)]
    [InlineData("src/Snugshelf.Import/SelfImport/SelfImportErrors.cs", true)]
    [InlineData("src/Snugshelf.Server/Api/SelfImportEndpoints.cs", true)]
    [InlineData("src/Snugshelf.Core/Configuration/SnugshelfSettings.cs", true)]
    [InlineData("src/Snugshelf.Server/Views/Routes/Other/WebUiPages.cs", true)]
    [InlineData("src/Snugshelf.Import/Plex/PlexSource.cs", false)]
    [InlineData("src/Snugshelf.Import/ImportModule.cs", false)]
    [InlineData("src/Snugshelf.Import/Sources/ImportSourceConnections.cs", false)]
    [InlineData("src/Snugshelf.Server/Views/Routes/Other/SettingsSelfImportViewRoute.cs", false)]
    [InlineData("src/Snugshelf.Data.Postgres/Migrations/20261120120000_Initial.cs", false)]
    [InlineData("src/Snugshelf.Import/obj/Debug/net10.0/Generated.cs", false)]
    [InlineData("src/Snugshelf.Server/bin/Debug/net10.0/Generated.cs", false)]
    public void The_scope_is_src_without_the_plex_code_the_exceptions_and_migrations(string path, bool inScope)
    {
        Assert.Equal(inScope, InScope(path));
    }

    private static List<int> Scan(string text, IReadOnlyCollection<string> allowed)
    {
        var lines = text.Split('\n');
        return
        [
            .. Enumerable.Range(0, lines.Length)
                .Where(i => PlexLiteral().IsMatch(lines[i])
                    || PlexNamespacePattern().IsMatch(lines[i])
                    || PlexIdentifierWord().Matches(lines[i]).Any(m => !allowed.Contains(m.Value)))
                .Select(i => i + 1),
        ];
    }

    private static string[] Allowed(string relative) => AllowedIdentifiers.GetValueOrDefault(relative, []);

    private static bool InScope(string relative) =>
        relative.StartsWith("src/", StringComparison.Ordinal)
        && !relative.Contains("/bin/", StringComparison.Ordinal)
        && !relative.Contains("/obj/", StringComparison.Ordinal)
        && !relative.Contains("/Migrations/", StringComparison.Ordinal)
        && !PlexAllowed.Any(a => relative.StartsWith(a, StringComparison.Ordinal));

    [GeneratedRegex(@"\b\w*Plex[A-Z0-9_]\w*")]
    private static partial Regex PlexIdentifierWord();

    [GeneratedRegex(@"\bSnugshelf\.Import\.Plex\b")]
    private static partial Regex PlexNamespacePattern();

    [GeneratedRegex("""["']plex["']""")]
    private static partial Regex PlexLiteral();
}
