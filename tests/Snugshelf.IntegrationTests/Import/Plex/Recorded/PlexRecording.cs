using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Tests.Shared.Plex;

namespace Snugshelf.IntegrationTests.Import.Plex.Recorded;

/// <summary>
/// Compares the requests the fake Plex and plex.tv received with <c>Recorded/Fixtures/{flow}.json</c>, one line per
/// request in the order they came: method, host, path, raw query, body, client identifier, whose token, page and accepted
/// type. The own client identifier of the server stands as <see cref="OwnIdentifier"/>. No flow asks in parallel, so the
/// order counts. <c>SNUGSHELF_UPDATE_FIXTURES=1</c> rewrites the files.
/// </summary>
internal static class PlexRecording
{
    public const string OwnIdentifier = "{own}";

    private const string UpdateVariable = "SNUGSHELF_UPDATE_FIXTURES";

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly Dictionary<string, string> TokenOwners = new(StringComparer.Ordinal)
    {
        [PlexScenario.OwnerToken] = "owner",
        [PlexScenario.HomeToken] = "home",
        [PlexScenario.FriendToken] = "friend",
        [PlexSelfImportTests.UserToken] = "signed-in",
    };

    private static string Folder => Path.Combine(RepoRoot(), "tests", "Snugshelf.IntegrationTests", "Import", "Plex", "Recorded", "Fixtures");

    /// <summary>Compares and empties the log of <paramref name="server"/>, so the next flow starts at its first request.</summary>
    public static async Task AssertAsync(string flow, PlexFakeServer server, string? ownIdentifier, CancellationToken cancellationToken)
    {
        var actual = "[\n" + string.Join(",\n", server.Requests.Select(r => "  " + Line(r, ownIdentifier))) + "\n]\n";
        server.Requests.Clear();
        var file = Path.Combine(Folder, flow + ".json");
        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            Directory.CreateDirectory(Folder);
            await File.WriteAllTextAsync(file, actual, cancellationToken);
            return;
        }
        Assert.True(File.Exists(file), $"{flow}.json is missing, record it with {UpdateVariable}=1.");
        Assert.Equal(await File.ReadAllTextAsync(file, cancellationToken), actual, ignoreLineEndingDifferences: true);
    }

    private static string Line(PlexRequest request, string? ownIdentifier)
    {
        var line = new JsonObject
        {
            ["method"] = request.Method,
            ["host"] = request.Uri.GetLeftPart(UriPartial.Authority),
            ["path"] = request.Uri.AbsolutePath,
        };
        if (request.Uri.Query.Length > 0)
            line["query"] = request.Uri.Query;
        if (request.Body is { } body)
            line["body"] = JsonNode.Parse(body);
        if (request.ClientIdentifier is { } identifier)
            line["client"] = identifier == ownIdentifier ? OwnIdentifier : identifier;
        if (request.Token is { } token)
            line["token"] = TokenOwners[token];
        if (request.Start is { } start)
            line["page"] = $"{start}+{request.Size}";
        if (request.Accept.Length > 0)
            line["accept"] = request.Accept;
        return line.ToJsonString(Json);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Snugshelf.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Snugshelf.slnx not found above the test output.");
    }
}
