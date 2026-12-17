using System.Text.RegularExpressions;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// No core file names a video item kind or video library type (D165, work package Scope 5): only the video module and
/// the host's video view builders may. A source scan, because <c>LibraryTypeNames</c> members are constants that inline as
/// plain strings, and an IL string scan would also hit unrelated literals such as section ids.
/// </summary>
public sealed partial class ItemKindNames
{
    private static readonly string[] Allowed =
    [
        "src/Snugshelf.LibraryTypes.Video/",
        "src/Snugshelf.Server/Views/Kinds/Video/",
    ];

    /// <summary>The forbidden patterns by name; the negative control expects each one in the fixture.</summary>
    private static readonly (string Name, Regex Pattern)[] Patterns =
    [
        ("LibraryTypeNames video member", LibraryTypeNamesPattern()),
        ("VideoKinds", VideoKindsPattern()),
        ("ItemKind parse of a video kind", ParsePattern()),
        ("ItemKind construction of a video kind", ConstructionPattern()),
    ];

    [Fact]
    public void No_core_file_names_a_video_kind_or_video_library_type()
    {
        var root = RepoPaths.Root;
        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (!InScope(relative))
                continue;
            violations.AddRange(Scan(File.ReadAllText(file)).Select(v => $"{relative}:{v.Line}: {v.Name}"));
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void The_scan_reports_every_pattern_of_the_fixture()
    {
        var fixture = File.ReadAllText(Path.Combine(RepoPaths.Root, "tests", "Snugshelf.ArchitectureTests", "ItemKindNames.fixture.txt"));

        var found = Scan(fixture).Select(v => v.Name).Distinct().Order(StringComparer.Ordinal).ToList();

        Assert.Equal(Patterns.Select(p => p.Name).Order(StringComparer.Ordinal), found);
        Assert.Equal(11, Scan(fixture).Count);
    }

    [Theory]
    [InlineData("src/Snugshelf.Metadata/Items/ItemService.cs", true)]
    [InlineData("src/Snugshelf.Server/Views/Kinds/Library/ShelfLibraryViewBuilder.cs", true)]
    [InlineData("src/Snugshelf.LibraryTypes.Video/VideoKinds.cs", false)]
    [InlineData("src/Snugshelf.Server/Views/Kinds/Video/VideoSections.cs", false)]
    [InlineData("src/Snugshelf.Data.Sqlite/Migrations/20261217214928_NeutralItemKinds.cs", false)]
    [InlineData("src/Snugshelf.Server/obj/Debug/net10.0/Generated.cs", false)]
    public void The_scope_is_src_without_the_video_code_migrations_and_build_output(string path, bool inScope)
    {
        Assert.Equal(inScope, InScope(path));
    }

    private static bool InScope(string relative) =>
        !Allowed.Any(a => relative.StartsWith(a, StringComparison.Ordinal))
        && !relative.Contains("/Migrations/", StringComparison.Ordinal)
        && !relative.Contains("/bin/", StringComparison.Ordinal)
        && !relative.Contains("/obj/", StringComparison.Ordinal);

    private static List<(int Line, string Name)> Scan(string text)
    {
        var found = new List<(int Line, string Name)>();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            foreach (var (name, pattern) in Patterns)
            {
                found.AddRange(pattern.Matches(lines[i]).Select(_ => (i + 1, name)));
            }
        }
        return found;
    }

    [GeneratedRegex(@"LibraryTypeNames\.(Movies|Shows|Clips)\b")]
    private static partial Regex LibraryTypeNamesPattern();

    [GeneratedRegex("VideoKinds")]
    private static partial Regex VideoKindsPattern();

    [GeneratedRegex(@"ItemKind\.(Parse|TryParse|FromStored)\(""(movie|show|season|episode|clip)""")]
    private static partial Regex ParsePattern();

    [GeneratedRegex(@"new ItemKind\(""(movie|show|season|episode|clip)""")]
    private static partial Regex ConstructionPattern();
}
