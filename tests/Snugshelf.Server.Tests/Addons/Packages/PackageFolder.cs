namespace Snugshelf.Server.Tests.Addons.Packages;

/// <summary>A temporary folder with an addon source tree and room for staging; deleted on dispose.</summary>
internal sealed class PackageFolder : IDisposable
{
    public const string GoldenManifest = """{"id":"org.example.golden","version":"1.0.0"}""";

    public PackageFolder()
    {
        Root = Path.Combine(Path.GetTempPath(), "snugshelf-pkg-" + Guid.NewGuid().ToString("N"));
        Source = Path.Combine(Root, "source");
        Staging = Path.Combine(Root, "staging");
        Directory.CreateDirectory(Source);
    }

    public string Root { get; }

    public string Source { get; }

    public string Staging { get; }

    /// <summary>The fixed two-file package of the golden digest: <c>addon.json</c> and <c>lib/Golden.dll</c>.</summary>
    public static PackageFolder Golden()
    {
        var folder = new PackageFolder();
        folder.Add("addon.json", GoldenManifest);
        folder.Add("lib/Golden.dll", "golden");
        return folder;
    }

    public void Add(string relativePath, string content)
    {
        var path = Path.Combine(Source, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public void Dispose()
    {
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }
}
