using System.Text;
using System.Text.Json;
using Snugshelf.Core.Import;
using Snugshelf.Core.Paths;
using Snugshelf.Import.Matching;

namespace Snugshelf.Import.Tests;

/// <summary>
/// Pfad-Normalisierung je Plattform (IMPORT „Pfade je Plattform“) gegen die Fixtures <c>tests/fixtures/plex/paths/</c>:
/// jeder Part liegt nach dem Schlüssel unter seiner Location, NFD (macOS, Synology) und NFC treffen sich.
/// </summary>
public class SourcePathsTests
{
    public static TheoryData<string, SourcePlatform> Platforms => new()
    {
        { "linux", SourcePlatform.Posix },
        { "synology", SourcePlatform.Posix },
        { "windows", SourcePlatform.Windows },
        { "macos", SourcePlatform.MacOs },
    };

    private static (List<string> Locations, List<string> Files) Read(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "plex", "paths", name + ".json")));
        var container = doc.RootElement.GetProperty("MediaContainer");
        var locations = container.GetProperty("Directory").EnumerateArray()
            .SelectMany(d => d.GetProperty("Location").EnumerateArray()).Select(l => l.GetProperty("path").GetString()!).ToList();
        var files = container.GetProperty("Metadata").EnumerateArray()
            .SelectMany(m => m.GetProperty("Media").EnumerateArray())
            .SelectMany(m => m.GetProperty("Part").EnumerateArray()).Select(p => p.GetProperty("file").GetString()!).ToList();
        return (locations, files);
    }

    [Theory]
    [MemberData(nameof(Platforms))]
    public void Every_part_lies_under_a_location_after_normalizing(string fixture, SourcePlatform platform)
    {
        var (locations, files) = Read(fixture);
        var roots = locations.Select(l => SourcePaths.Key(l, platform).TrimEnd('/') + "/").ToList();

        Assert.NotEmpty(files);
        Assert.All(files, f =>
        {
            var key = SourcePaths.Key(f, platform);
            Assert.DoesNotContain('\\', key);
            Assert.True(key.IsNormalized(NormalizationForm.FormC), key);
            Assert.Contains(roots, r => key.StartsWith(r, StringComparison.Ordinal));
        });
    }

    [Fact]
    public void Nfd_and_nfc_give_the_same_key()
    {
        var nfd = "/volume1/video/Filme/Ame\u0301lie (2001)/Ame\u0301lie (2001).mkv";
        var nfc = "/volume1/video/Filme/Am\u00e9lie (2001)/Am\u00e9lie (2001).mkv";

        Assert.Equal(SourcePaths.Key(nfc, SourcePlatform.Posix), SourcePaths.Key(nfd, SourcePlatform.Posix));
    }

    [Fact]
    public void Case_counts_only_on_posix()
    {
        Assert.True(SourcePaths.AreEqual(@"D:\Filme\X.mkv", "d:/filme/x.MKV", SourcePlatform.Windows));
        Assert.True(SourcePaths.AreEqual("/Volumes/Media/X.mkv", "/volumes/media/x.mkv", SourcePlatform.MacOs));
        Assert.False(SourcePaths.AreEqual("/data/X.mkv", "/data/x.mkv", SourcePlatform.Posix));
    }

    [Fact]
    public void Windows_long_path_prefixes_are_removed()
    {
        Assert.Equal("D:/Filme/X.mkv", SourcePaths.Normalize(@"\\?\D:\Filme\X.mkv", SourcePlatform.Windows));
        Assert.Equal("//nas/serien/X.mkv", SourcePaths.Normalize(@"\\?\UNC\nas\serien\X.mkv", SourcePlatform.Windows));
    }

    [Fact]
    public void Normalize_keeps_case_for_the_forward_mapping()
    {
        Assert.Equal("D:/Filme/Nordlicht.mkv", SourcePaths.Normalize(@"D:\Filme\Nordlicht.mkv", SourcePlatform.Windows));
        var mappings = SourcePaths.NormalizeMappings([new PathMapping(@"D:\Filme", "/media/filme")], SourcePlatform.Windows);
        Assert.Equal("D:/Filme", Assert.Single(mappings).From);
        Assert.Equal("/media/filme", mappings[0].To);
    }
}
