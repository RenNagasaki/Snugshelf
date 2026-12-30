using System.Text.Json;

namespace Snugshelf.Addons.Arr.Tests;

/// <summary>Webhook payloads of Sonarr and Radarr (fixtures in <c>tests/fixtures/arr</c>): the paths in them and what they start.</summary>
public sealed class ArrWebhookTests
{
    private static readonly Guid One = OperationRig.Id(1);

    private static readonly Guid Two = OperationRig.Id(2);

    private readonly OperationRig _rig = new();

    public ArrWebhookTests()
    {
        _rig.Host.Add(1, ArrNames.Radarr, "Radarr", "http://one", """{"pathMappings":[{"from":"/movies","to":"/media/movies"}],"removeEntryAfterDelete":false}""");
        _rig.Host.Add(2, ArrNames.Sonarr, "Sonarr", "http://two", """{"pathMappings":[{"from":"/tv","to":"/media/tv"}],"removeEntryAfterDelete":false}""");
    }

    private Task<string> PostAsync(string body, Guid instance) => _rig.CallAsync(ArrOperations.ArrWebhook, body, null, ("instanceId", instance));

    private static List<(string Path, bool IsFile)> Paths(string fixture)
    {
        using var payload = JsonDocument.Parse(ArrFixture.Answer(fixture));
        return [.. ArrWebhookReceiver.ForeignPaths(payload.RootElement, payload.RootElement.GetProperty("eventType").GetString()!)];
    }

    [Fact]
    public void Sonarr_download_names_the_new_and_the_replaced_file() =>
        Assert.Equal(
            [
                ("/tv/Northern Lights (2019)/Season 01/Northern Lights (2019) - S01E02 - Thaw [WEBDL-1080p].mkv", true),
                ("/tv/Northern Lights (2019)/Season 01/Northern Lights (2019) - S01E02 - Thaw [HDTV-720p].mkv", true),
            ],
            Paths("sonarr-webhook-download.json"));

    [Fact]
    public void Radarr_download_names_the_movie_file() =>
        Assert.Equal([("/movies/Quiet Orbit (2021)/Quiet Orbit (2021) [Bluray-1080p].mkv", true)], Paths("radarr-webhook-download.json"));

    [Fact]
    public void Rename_names_old_and_new_paths() =>
        Assert.Equal(
            [
                ("/tv/Northern Lights (2019)/Season 1/Northern Lights - S01E01 - Pilot.mkv", true),
                ("/tv/Northern Lights (2019)/Season 01/Northern Lights (2019) - S01E01 - Pilot [WEBDL-1080p].mkv", true),
            ],
            Paths("sonarr-webhook-rename.json"));

    [Fact]
    public void Movie_delete_scans_the_movie_folder() =>
        Assert.Equal([("/movies/Quiet Orbit (2021)", false)], Paths("radarr-webhook-moviedelete.json"));

    [Fact]
    public async Task A_download_reports_queue_holdings_and_the_folder_of_its_files_once()
    {
        Assert.Equal("""200 {"eventType":"Download","folders":1,"ignored":0}""", await PostAsync(ArrFixture.Answer("sonarr-webhook-download.json"), Two));

        Assert.Equal([$"queue {Two}", $"holdings {Two}", $"folders {Two} /media/tv/Northern Lights (2019)/Season 01"], _rig.Events.Lines);
        Assert.Equal(["Get", "ListLibraries"], _rig.Host.Calls);
    }

    [Fact]
    public async Task A_rename_reports_only_its_folders_in_order()
    {
        Assert.Equal("""200 {"eventType":"Rename","folders":2,"ignored":0}""", await PostAsync(ArrFixture.Answer("sonarr-webhook-rename.json"), Two));

        Assert.Equal([$"folders {Two} /media/tv/Northern Lights (2019)/Season 01|/media/tv/Northern Lights (2019)/Season 1"], _rig.Events.Lines);
    }

    [Theory]
    [InlineData("Grab", "queue")]
    [InlineData("grab", "queue")]
    [InlineData("MovieAdded", "holdings")]
    [InlineData("SeriesAdd", "holdings")]
    [InlineData("Test", null)]
    [InlineData("Health", null)]
    public async Task Events_without_files_start_no_scan(string eventType, string? reported)
    {
        Assert.Equal($$"""200 {"eventType":"{{eventType}}","folders":0,"ignored":0}""",
            await PostAsync($$"""{"movie":{"folderPath":"/movies/A"},"eventType":"{{eventType}}"}""", One));

        Assert.Equal(reported is null ? [] : [$"{reported} {One}"], _rig.Events.Lines);
    }

    [Theory]
    [InlineData("MovieDelete")]
    [InlineData("MovieFileDelete")]
    public async Task A_deletion_reports_holdings_and_the_folder(string eventType)
    {
        Assert.Equal($$"""200 {"eventType":"{{eventType}}","folders":1,"ignored":0}""",
            await PostAsync($$"""{"movie":{"folderPath":"/movies/A"},"eventType":"{{eventType}}"}""", One));

        Assert.Equal([$"holdings {One}", $"folders {One} /media/movies/A"], _rig.Events.Lines);
    }

    [Fact]
    public async Task Paths_outside_the_libraries_of_the_kind_are_counted_and_not_reported()
    {
        Assert.Equal("""200 {"eventType":"Rename","folders":0,"ignored":3}""", await PostAsync(
            """{"eventType":"Rename","renamedMovieFiles":[{"path":"/media/tv/A/a.mkv","previousPath":"/other/a.mkv"},{"path":"relative.mkv"}]}""", One));

        Assert.Empty(_rig.Events.Lines);
        Assert.Equal(3, _rig.Log.Count);
        Assert.All(_rig.Log, line => Assert.DoesNotContain("mkv", line, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"eventType":5}""")]
    public async Task A_payload_without_an_event_is_confirmed_without_effect(string payload)
    {
        Assert.Equal("""200 {"eventType":"","folders":0,"ignored":0}""", await PostAsync(payload, One));

        Assert.Empty(_rig.Host.Calls);
        Assert.Empty(_rig.Events.Lines);
    }

    [Fact]
    public async Task An_instance_deleted_after_the_secret_check_changes_nothing()
    {
        Assert.Equal("""200 {"eventType":"Download","folders":0,"ignored":0}""", await PostAsync(ArrFixture.Answer("radarr-webhook-download.json"), OperationRig.Id(77)));

        Assert.Empty(_rig.Events.Lines);
    }
}
