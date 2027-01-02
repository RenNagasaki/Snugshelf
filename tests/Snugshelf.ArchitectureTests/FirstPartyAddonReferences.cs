using System.Text.Json;
using System.Xml.Linq;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// A first-party addon reaches the host only through the addon contract: neither the project file nor the resolved graph
/// of any <c>src/Snugshelf.Addons.*</c> project names another project of the solution or EF Core. The graph is the
/// committed <c>packages.lock.json</c>, which the CI restores in locked mode; <c>project.assets.json</c> needs a restore.
/// </summary>
internal static class FirstPartyAddonReferences
{
    private const string LockFile = "packages.lock.json";

    private static readonly string[] ReferenceItems = ["ProjectReference", "PackageReference", "Reference"];

    /// <summary>The project files of the addons, found by name.</summary>
    public static IReadOnlyList<string> Projects() =>
    [
        .. Directory.EnumerateDirectories(Path.Combine(RepoPaths.Root, "src"), "Snugshelf.Addons.*")
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.csproj"))
            .Where(file => Path.GetFileNameWithoutExtension(file) != Layering.AddonsAbstractions)
            .Order(StringComparer.Ordinal),
    ];

    public static IReadOnlyList<string> Violations(string projectFile)
    {
        var lockFile = Path.Combine(Path.GetDirectoryName(projectFile)!, LockFile);
        return File.Exists(lockFile)
            ? Violations(File.ReadAllText(projectFile), File.ReadAllText(lockFile))
            : [$"{LockFile} is missing"];
    }

    public static IReadOnlyList<string> Violations(string projectXml, string lockJson) =>
    [
        .. Direct(projectXml).Where(IsForbidden).Select(name => $"project file: {name}"),
        .. Resolved(lockJson).Where(IsForbidden).Select(name => $"{LockFile}: {name}"),
    ];

    private static IEnumerable<string> Direct(string projectXml) =>
        XDocument.Parse(projectXml).Descendants()
            .Where(e => ReferenceItems.Contains(e.Name.LocalName))
            .SelectMany(e => ((string?)e.Attribute("Include") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(include => include.Replace('\\', '/').Split('/')[^1])
            .Select(name => name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ? name[..^".csproj".Length] : name);

    private static List<string> Resolved(string lockJson)
    {
        using var document = JsonDocument.Parse(lockJson);
        return
        [
            .. document.RootElement.GetProperty("dependencies").EnumerateObject()
                .SelectMany(framework => framework.Value.EnumerateObject())
                .SelectMany(entry => Needs(entry.Value).Prepend(entry.Name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase),
        ];
    }

    private static IEnumerable<string> Needs(JsonElement entry) =>
        entry.TryGetProperty("dependencies", out var needs) ? needs.EnumerateObject().Select(n => n.Name) : [];

    private static bool IsForbidden(string name) =>
        name.Contains("EntityFrameworkCore", StringComparison.OrdinalIgnoreCase)
        || (name.StartsWith("Snugshelf.", StringComparison.OrdinalIgnoreCase)
            && !name.Equals(Layering.AddonsAbstractions, StringComparison.OrdinalIgnoreCase));
}

public sealed class FirstPartyAddonReferencesTests
{
    private const string CleanProject = """
        <Project Sdk="Microsoft.NET.Sdk">
          <ItemGroup>
            <ProjectReference Include="../Snugshelf.Addons.Abstractions/Snugshelf.Addons.Abstractions.csproj" />
            <PackageReference Include="Acme.Store" />
          </ItemGroup>
        </Project>
        """;

    private const string CleanLock = """
        { "version": 2, "dependencies": { "net10.0": {
          "Acme.Store": { "type": "Direct", "resolved": "1.0.0", "dependencies": { "Acme.Text": "1.0.0" } },
          "Acme.Text": { "type": "Transitive", "resolved": "1.0.0" },
          "snugshelf.addons.abstractions": { "type": "Project" } } } }
        """;

    public static TheoryData<string> Addons() => [.. FirstPartyAddonReferences.Projects().Select(p => Path.GetRelativePath(RepoPaths.Root, p).Replace('\\', '/'))];

    [Fact]
    public void Every_first_party_addon_is_found()
    {
        string[] known =
        [
            "Snugshelf.Addons.Arr", "Snugshelf.Addons.Nfo", "Snugshelf.Addons.Plex",
            "Snugshelf.Addons.Tmdb", "Snugshelf.Addons.Video", "Snugshelf.Addons.YouTube",
        ];

        Assert.Empty(known.Except(FirstPartyAddonReferences.Projects().Select(p => Path.GetFileNameWithoutExtension(p))));
    }

    [Theory]
    [MemberData(nameof(Addons))]
    public void An_addon_references_only_the_abstractions_and_never_ef_core(string project) =>
        Assert.Empty(FirstPartyAddonReferences.Violations(Path.Combine(RepoPaths.Root, project)));

    [Fact]
    public void The_leaky_fixture_is_a_violation_in_the_project_file_and_in_the_graph()
    {
        var violations = FirstPartyAddonReferences.Violations(
            Path.Combine(RepoPaths.Root, "tests", "Snugshelf.Addons.Fixtures.Leaky", "Snugshelf.Addons.Fixtures.Leaky.csproj"));

        Assert.Equal(
            [
                "project file: Snugshelf.Data",
                "packages.lock.json: Microsoft.EntityFrameworkCore",
                "packages.lock.json: Microsoft.EntityFrameworkCore.Abstractions",
                "packages.lock.json: Microsoft.EntityFrameworkCore.Analyzers",
                "packages.lock.json: Microsoft.EntityFrameworkCore.Relational",
                "packages.lock.json: snugshelf.core",
                "packages.lock.json: snugshelf.data",
            ],
            violations);
    }

    [Fact]
    public void Ef_core_behind_a_package_is_a_violation_and_other_packages_are_none()
    {
        var behindStore = CleanLock.Replace("\"Acme.Text\": \"1.0.0\"", "\"Microsoft.EntityFrameworkCore.Sqlite\": \"10.0.0\"", StringComparison.Ordinal);

        Assert.Empty(FirstPartyAddonReferences.Violations(CleanProject, CleanLock));
        Assert.Equal(["packages.lock.json: Microsoft.EntityFrameworkCore.Sqlite"], FirstPartyAddonReferences.Violations(CleanProject, behindStore));
    }

    [Theory]
    [InlineData("<ProjectReference Include=\"..\\Snugshelf.Core\\Snugshelf.Core.csproj\" />", "Snugshelf.Core")]
    [InlineData("<ProjectReference Include=\"../Snugshelf.Addons.Video/Snugshelf.Addons.Video.csproj\" />", "Snugshelf.Addons.Video")]
    [InlineData("<PackageReference Include=\"Npgsql.EntityFrameworkCore.PostgreSQL\" />", "Npgsql.EntityFrameworkCore.PostgreSQL")]
    [InlineData("<Reference Include=\"Snugshelf.Data\" HintPath=\"lib/Snugshelf.Data.dll\" />", "Snugshelf.Data")]
    public void A_direct_reference_is_a_violation_before_the_lock_file_knows_it(string item, string name)
    {
        var project = CleanProject.Replace("<PackageReference Include=\"Acme.Store\" />", item, StringComparison.Ordinal);

        Assert.Equal([$"project file: {name}"], FirstPartyAddonReferences.Violations(project, CleanLock));
    }
}
