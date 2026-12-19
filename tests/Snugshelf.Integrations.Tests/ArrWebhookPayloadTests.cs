using System.Text.Json;
using Snugshelf.Integrations.Arr;

namespace Snugshelf.Integrations.Tests;

/// <summary>Pfade aus den Webhook-Payloads von Sonarr/Radarr (Fixtures in <c>tests/fixtures/arr</c>, Form laut <c>Webhook*Payload.cs</c>).</summary>
public sealed class ArrWebhookPayloadTests
{
    private static JsonElement Fixture(string name) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "arr", name))).RootElement;

    private static List<(string Path, bool IsFile)> Paths(string fixture)
    {
        var payload = Fixture(fixture);
        return [.. ArrWebhookReceiver.ForeignPaths(payload, payload.GetProperty("eventType").GetString()!)];
    }

    [Fact]
    public void Sonarr_download_names_the_new_and_the_replaced_file()
    {
        var paths = Paths("sonarr-webhook-download.json");
        Assert.Equal(2, paths.Count);
        Assert.All(paths, p => Assert.True(p.IsFile));
        Assert.Contains(paths, p => p.Path.EndsWith("Thaw [WEBDL-1080p].mkv", StringComparison.Ordinal));
        Assert.Contains(paths, p => p.Path.EndsWith("Thaw [HDTV-720p].mkv", StringComparison.Ordinal));
    }

    [Fact]
    public void Radarr_download_names_the_movie_file() =>
        Assert.Equal([("/movies/Quiet Orbit (2021)/Quiet Orbit (2021) [Bluray-1080p].mkv", true)], Paths("radarr-webhook-download.json"));

    [Fact]
    public void Rename_names_old_and_new_paths()
    {
        var paths = Paths("sonarr-webhook-rename.json");
        Assert.Equal(2, paths.Count);
        Assert.Contains(paths, p => p.Path.Contains("/Season 1/", StringComparison.Ordinal));
        Assert.Contains(paths, p => p.Path.Contains("/Season 01/", StringComparison.Ordinal));
    }

    [Fact]
    public void Movie_delete_scans_the_movie_folder() =>
        Assert.Equal([("/movies/Quiet Orbit (2021)", false)], Paths("radarr-webhook-moviedelete.json"));
}
