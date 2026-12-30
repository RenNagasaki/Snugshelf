using System.Net;
using System.Text.Json;

namespace Snugshelf.Addons.Arr.Tests;

/// <summary>The connection test: a problem of the instance is an answer, not an error.</summary>
public sealed class ArrConnectionTestTests
{
    private const string Mapped = """{"pathMappings":[{"from":"/movies","to":"/media/movies"}],"removeEntryAfterDelete":false}""";

    private readonly OperationRig _rig = new();

    private Task<string> TestAsync(int instance = 1) => _rig.AdminAsync(ArrOperations.TestArrInstance, null, ("id", OperationRig.Id(instance)));

    [Fact]
    public async Task A_good_instance_shows_folders_profiles_tags_and_what_lies_under_the_libraries()
    {
        _rig.Host.Add(1, ArrNames.Radarr, "Radarr", "http://one", Mapped);

        Assert.Equal(OperationRig.OneLine("""
            200 {"success":true,"code":null,"message":null,"appName":"Radarr","version":"5.26.2.10099",
            "rootFolders":[{"path":"/movies","accessible":true,"localPath":"/media/movies","localExists":false}],
            "qualityProfiles":[{"id":6,"name":"HD-1080p"},{"id":9,"name":"Ultra-HD"}],"tags":[{"id":3,"label":"family"},{"id":5,"label":"4k"}],
            "ownership":{"entries":3,"underLibraries":2,"unmapped":1}}
            """), await TestAsync());
    }

    [Fact]
    public async Task A_root_folder_exists_when_its_mapping_leads_to_a_folder()
    {
        var folder = Directory.CreateTempSubdirectory("snugshelf-arr-");
        try
        {
            var local = JsonSerializer.Serialize(folder.FullName);
            _rig.Host.Add(2, ArrNames.Sonarr, "Sonarr", "http://two", $$"""{"pathMappings":[{"from":"/tv","to":{{local}}}],"removeEntryAfterDelete":false}""");

            var answer = await TestAsync(2);

            Assert.Contains(OperationRig.OneLine($$"""
                "rootFolders":[{"path":"/tv","accessible":true,"localPath":{{local}},"localExists":true},
                {"path":"/anime","accessible":false,"localPath":"/anime","localExists":false}]
                """), answer, StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete();
        }
    }

    [Fact]
    public async Task An_unreadable_key_is_said_without_a_call()
    {
        _rig.Host.Add(1, ArrNames.Radarr, "Radarr", "http://one");
        _rig.Host.Keys[OperationRig.Id(1)] = null;

        Assert.Equal(OperationRig.OneLine("""
            200 {"success":false,"code":"arr.api_key_unreadable","message":"The stored API key cannot be decrypted. Enter it again.","appName":null,"version":null,
            "rootFolders":[],"qualityProfiles":[],"tags":[],"ownership":null}
            """), await TestAsync());
        Assert.Empty(_rig.Arr.Requests);
    }

    [Fact]
    public async Task An_instance_of_the_other_kind_is_named_and_asked_nothing_else()
    {
        _rig.Host.Add(1, ArrNames.Sonarr, "Sonarr", "http://one");

        Assert.Equal(OperationRig.OneLine("""
            200 {"success":false,"code":"arr.kind_mismatch","message":"The instance is Radarr, not Sonarr.","appName":"Radarr","version":"5.26.2.10099",
            "rootFolders":[],"qualityProfiles":[],"tags":[],"ownership":null}
            """), await TestAsync());
        Assert.Equal(["one GET /api/v3/system/status"], _rig.Arr.Requests);
    }

    [Theory]
    [InlineData("system/status", HttpStatusCode.Unauthorized, "arr.unauthorized", "null")]
    [InlineData("system/status", HttpStatusCode.InternalServerError, "arr.bad_response", "null")]
    [InlineData("tag", HttpStatusCode.Forbidden, "arr.unauthorized", "\"Radarr\"")]
    public async Task A_failed_call_keeps_only_the_app_known_before_it(string path, HttpStatusCode status, string code, string appName)
    {
        _rig.Host.Add(1, ArrNames.Radarr, "Radarr", "http://one", Mapped);
        _rig.Arr.On("one GET /api/v3/" + path, status: status);

        var answer = await TestAsync();

        Assert.StartsWith($$"""200 {"success":false,"code":"{{code}}",""", answer, StringComparison.Ordinal);
        Assert.Contains($"\"appName\":{appName},", answer, StringComparison.Ordinal);
        Assert.EndsWith(",\"rootFolders\":[],\"qualityProfiles\":[],\"tags\":[],\"ownership\":null}", answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_instance_that_does_not_list_its_entries_still_shows_the_rest()
    {
        _rig.Host.Add(1, ArrNames.Radarr, "Radarr", "http://one", Mapped);
        _rig.Arr.On("one GET /api/v3/movie", status: HttpStatusCode.InternalServerError);

        Assert.Equal(OperationRig.OneLine("""
            200 {"success":false,"code":"arr.bad_response","message":"The instance did not list its entries.","appName":"Radarr","version":"5.26.2.10099",
            "rootFolders":[{"path":"/movies","accessible":true,"localPath":"/media/movies","localExists":false}],
            "qualityProfiles":[{"id":6,"name":"HD-1080p"},{"id":9,"name":"Ultra-HD"}],"tags":[{"id":3,"label":"family"},{"id":5,"label":"4k"}],"ownership":null}
            """), await TestAsync());
    }
}
