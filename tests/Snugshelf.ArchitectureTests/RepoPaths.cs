using System.Xml.Linq;

namespace Snugshelf.ArchitectureTests;

internal static class RepoPaths
{
    public static string Root { get; } = FindRoot();

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Snugshelf.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Snugshelf.slnx nicht gefunden");
    }

    /// <summary>Projektname → direkt referenzierte Projekte, gelesen aus src/*/*.csproj.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyCollection<string>> SourceProjectGraph()
    {
        var graph = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
        foreach (var csproj in Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.csproj", SearchOption.AllDirectories))
        {
            var references = XDocument.Load(csproj)
                .Descendants("ProjectReference")
                .Select(e => Path.GetFileNameWithoutExtension((string?)e.Attribute("Include") ?? string.Empty))
                .Where(n => n.Length > 0)
                .ToArray();
            graph[Path.GetFileNameWithoutExtension(csproj)] = references;
        }

        return graph;
    }
}
