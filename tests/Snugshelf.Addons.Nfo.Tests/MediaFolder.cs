namespace Snugshelf.Addons.Nfo.Tests;

/// <summary>A temporary media folder with the files a test names.</summary>
internal sealed class MediaFolder : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("snugshelf-nfo").FullName;

    public string PathOf(params string[] parts) => Path.Combine([Root, .. parts]);

    public string Add(string relativePath, string content = "")
    {
        var path = PathOf(relativePath.Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
