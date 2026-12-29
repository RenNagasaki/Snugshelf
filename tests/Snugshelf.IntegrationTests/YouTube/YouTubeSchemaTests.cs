using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views;
using static Snugshelf.IntegrationTests.YouTube.YouTubeHosts;

namespace Snugshelf.IntegrationTests.YouTube;

/// <summary>
/// The host declares the schemas of the YouTube operations and the addon writes the bodies: one filled success answer of
/// every operation with a body against its schema. Both providers.
/// </summary>
public sealed class YouTubeSchemaTests(PostgresFixture postgres)
{
    private const string LibraryPath = "/api/v1/youtube/libraries/{libraryId}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_success_answer_matches_the_schema_of_its_operation(DatabaseKind kind)
    {
        var fake = new FakeYouTube { Subscriptions = [new(ChannelA, "Werkstatt", Start.AddYears(-1))] };
        fake.Feed(ChannelA, "Werkstatt", null, (Video(1), "Eins", Start.AddHours(-2)), (Video(2), "Zwei", Start.AddHours(-1)));
        fake.Uploads[ChannelA] = [new(Video(2), "Zwei", Start.AddHours(-1)), new(Video(1), "Eins", Start.AddHours(-2))];
        fake.Playlists["PLmine"] = new FakeYouTube.Playlist("Playlist", [new(Video(1), "Eins", Start.AddHours(-2)), new(Video(2), "Zwei", Start.AddHours(-1))]);
        fake.Videos[Video(1)] = new FakeYouTube.Video("Eins", ChannelA, "Werkstatt", Start.AddHours(-2));
        fake.Videos[Video(2)] = new FakeYouTube.Video("Zwei", ChannelA, "Werkstatt", Start.AddHours(-1));
        await using var scene = await LinkedSceneAsync(kind, postgres, fake);
        var api = JsonNode.Parse(await scene.Host.Client.GetStringAsync("/api/v1/openapi.json", Ct))!.AsObject();
        var library = $"/youtube/libraries/{scene.Library}";
        (string Method, string Template, string Url, object? Body, bool Admin)[] calls =
        [
            ("get", "/api/v1/youtube/settings", "/youtube/settings", null, true),
            ("put", "/api/v1/youtube/settings", "/youtube/settings", new { }, true),
            ("get", "/api/v1/youtube/account", "/youtube/account", null, false),
            ("post", "/api/v1/youtube/account/link", "/youtube/account/link", null, false),
            ("get", LibraryPath, library, null, false),
            ("get", LibraryPath + "/channels", library + "/channels", null, false),
            ("put", LibraryPath + "/channels/{channelId}/bell", $"{library}/channels/{ChannelA}/bell", new { on = false }, false),
            ("put", LibraryPath + "/videos/{videoId}/state", $"{library}/videos/{Video(1)}/state", new { positionSeconds = 90 }, false),
            ("get", LibraryPath + "/channels/{channelId}/videos", $"{library}/channels/{ChannelA}/videos", null, false),
            ("get", LibraryPath + "/videos", library + "/videos?limit=1", null, false),
            ("get", LibraryPath + "/playlists", library + "/playlists", null, false),
            ("get", LibraryPath + "/playlists/{playlistId}", library + "/playlists/PLmine", null, false),
            ("get", LibraryPath + "/videos/{videoId}", $"{library}/videos/{Video(1)}?from=playlist:PLmine", null, false),
            ("get", LibraryPath + "/videos/{videoId}/next", $"{library}/videos/{Video(1)}/next?from=playlist:PLmine&position=0", null, false),
        ];
        var withBody = api["paths"]!.AsObject().Where(p => p.Key.StartsWith("/api/v1/youtube/", StringComparison.Ordinal))
            .SelectMany(p => p.Value!.AsObject().Where(o => (o.Value as JsonObject)?["responses"]?["200"] is not null).Select(o => $"{o.Key} {p.Key}"));
        Assert.Equal(withBody.Order(StringComparer.Ordinal), calls.Select(c => $"{c.Method} {c.Template}").Order(StringComparer.Ordinal));

        var check = new SchemaCheck(api);
        foreach (var (method, template, url, body, admin) in calls)
        {
            var response = await scene.Host.SendAsync(HttpMethod.Parse(method), url, body, admin ? null : scene.User);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{method} {template}: {response.StatusCode} {text}");
            var schema = api["paths"]![template]![method]!["responses"]!["200"]!["content"]!["application/json"]!["schema"]!["$ref"]!.GetValue<string>();
            var name = schema[(schema.LastIndexOf('/') + 1)..];
            var answer = JsonNode.Parse(text)!.AsObject();
            var errors = check.Validate(answer, name);
            Assert.True(errors.Count == 0, $"{method} {template}: {string.Join("; ", errors)}");
            var declared = api["components"]!["schemas"]![name]!["properties"]!.AsObject().Select(p => p.Key);
            Assert.Empty(answer.Select(p => p.Key).Except(declared, StringComparer.Ordinal));
            if (answer["items"] is JsonArray items)
                Assert.NotEmpty(items);
        }
    }
}
