using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Snugshelf.IntegrationTests.Arr.Recorded;

/// <summary>
/// Compares the requests an instance received with <c>Recorded/Fixtures/{scenario}.json</c>: per host the ordered
/// requests with method, path (without the URL prefix), query and body. Every request counts, the order only within
/// one host, because several instances may be asked at once. <c>SNUGSHELF_UPDATE_FIXTURES=1</c> rewrites the files.
/// </summary>
internal static class ArrRecording
{
    private const string UpdateVariable = "SNUGSHELF_UPDATE_FIXTURES";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Folder => Path.Combine(RepoRoot(), "tests", "Snugshelf.IntegrationTests", "Arr", "Recorded", "Fixtures");

    public static async Task AssertAsync(string scenario, IEnumerable<ArrRequest> log, CancellationToken cancellationToken)
    {
        var actual = Write(log);
        var file = Path.Combine(Folder, scenario + ".json");
        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            Directory.CreateDirectory(Folder);
            await File.WriteAllTextAsync(file, actual, cancellationToken);
            return;
        }
        Assert.True(File.Exists(file), $"{scenario}.json is missing, record it with {UpdateVariable}=1.");
        Assert.Equal(await File.ReadAllTextAsync(file, cancellationToken), actual, ignoreLineEndingDifferences: true);
    }

    private static string Write(IEnumerable<ArrRequest> log)
    {
        var hosts = new JsonObject();
        foreach (var host in log.GroupBy(r => r.Host).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            hosts[host.Key] = new JsonArray([.. host.Select(r => (JsonNode)new JsonObject
            {
                ["method"] = r.Method.Method,
                ["path"] = r.Path,
                ["query"] = r.Query,
                ["body"] = r.Body is null ? null : JsonNode.Parse(r.Body),
            })]);
        }
        return hosts.ToJsonString(Json) + "\n";
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Snugshelf.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Snugshelf.slnx not found above the test output.");
    }
}
