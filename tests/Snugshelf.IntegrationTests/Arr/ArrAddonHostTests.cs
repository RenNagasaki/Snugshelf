using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Cleanup.Actions;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Cleanup.ArrDelete;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary>
/// The bundled addon <c>snugshelf.arr</c> in the real host on both databases: its twelve operations, no secret in what the
/// server writes or answers, and an instance that never finishes an answer.
/// </summary>
public sealed class ArrAddonHostTests(PostgresFixture postgres)
{
    private const string Instances = "/integrations/arr";

    private static readonly TimeSpan CallLimit = TimeSpan.FromSeconds(100);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(DatabaseKind.Postgres, null, "")]
    [InlineData(DatabaseKind.Sqlite, null, "")]
    [InlineData(DatabaseKind.Postgres, "/media/", "/media")]
    [InlineData(DatabaseKind.Sqlite, "/media/", "/media")]
    public async Task Every_operation_is_answered_by_the_bundled_addon(DatabaseKind kind, string? baseUrl, string basePath)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await using var host = await AddonFixtures.StartAsync(db, s => s.UseArr(new FakeArrHandler()), ("Http:BaseUrl", baseUrl));
        var library = (await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"))).Id;
        var mappings = new[] { new { from = "/movies", to = host.Folder("movies") } };

        var created = await CreatedAsync(await host.SendAsync(HttpMethod.Post, Instances,
            new { kind = "radarr", name = "Movies", baseUrl = "http://radarr.test", apiKey = FakeArrHandler.ApiKey, pathMappings = mappings }));
        var id = (string)created.Body["instance"]!["id"]!;
        Assert.Equal($"{basePath}/api/v1/integrations/arr/{id}", created.Location);
        Assert.Equal([id], (await JsonAsync(await host.SendAsync(HttpMethod.Get, Instances))).AsArray().Select(i => (string)i!["id"]!));
        Assert.Equal("Movies", (string)(await JsonAsync(await host.SendAsync(HttpMethod.Get, $"{Instances}/{id}")))["name"]!);
        var updated = await JsonAsync(await host.SendAsync(HttpMethod.Put, $"{Instances}/{id}",
            new { name = "Films", baseUrl = "http://radarr.test", pathMappings = mappings }));
        Assert.Equal((id, "Films"), ((string)updated["id"]!, (string)updated["name"]!));
        var tested = await JsonAsync(await host.SendAsync(HttpMethod.Post, $"{Instances}/{id}/test"));
        Assert.Equal((true, "Radarr"), ((bool)tested["success"]!, (string)tested["appName"]!));
        var coverage = Assert.Single((await JsonAsync(await host.SendAsync(HttpMethod.Get, Instances + "/libraries"))).AsArray())!;
        Assert.Equal((library.ToString(), "radarr", id, true),
            ((string)coverage["libraryId"]!, (string)coverage["kind"]!, (string)Assert.Single(coverage["instanceIds"]!.AsArray())!, (bool)coverage["complete"]!));

        var target = await CreatedAsync(await host.SendAsync(HttpMethod.Post, $"{Instances}/{id}/targets", Target("HD", null)));
        var targetId = (string)target.Body["id"]!;
        Assert.Equal($"{basePath}/api/v1/integrations/arr/targets/{targetId}", target.Location);
        var changed = await JsonAsync(await host.SendAsync(HttpMethod.Put, $"{Instances}/targets/{targetId}", Target("Full HD", (long)target.Body["version"]!)));
        Assert.Equal((targetId, "Full HD"), ((string)changed["id"]!, (string)changed["name"]!));
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"{Instances}/targets/{targetId}")).StatusCode);

        var first = (string)created.Body["webhookSecret"]!;
        var renewed = (string)(await JsonAsync(await host.SendAsync(HttpMethod.Post, $"{Instances}/{id}/webhook-secret")))["webhookSecret"]!;
        Assert.NotEqual(first, renewed);
        Assert.Equal((HttpStatusCode.Unauthorized, "arr.webhook_unauthorized"), await ServiceFixtureHost.ProblemAsync(await HookAsync(host, id, first)));
        Assert.Equal("""{"eventType":"Test","folders":0,"ignored":0}""", (await JsonAsync(await HookAsync(host, id, renewed))).ToJsonString());

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"{Instances}/{id}")).StatusCode);
        Assert.Equal((HttpStatusCode.NotFound, "arr.not_found"), await ServiceFixtureHost.ProblemAsync(await host.SendAsync(HttpMethod.Get, $"{Instances}/{id}")));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_operation_with_a_body_answers_400_without_one(DatabaseKind kind)
    {
        await using var running = await ArrTestHost.StartAsync(kind, postgres);
        var created = await running.CreateInstanceAsync(ArrApp.Radarr);
        var instance = created.Instance.Id;
        var target = await running.CreateTargetAsync(instance, ArrApp.Radarr);
        (HttpMethod Method, string Path)[] operations =
        [
            (HttpMethod.Post, Instances), (HttpMethod.Put, $"{Instances}/{instance}"), (HttpMethod.Post, $"{Instances}/{instance}/targets"),
            (HttpMethod.Put, $"{Instances}/targets/{target}"),
        ];

        foreach (var (method, path) in operations)
        {
            var response = await running.SendAsync(method, path);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{method} {path}: {response.StatusCode}");
        }

        Assert.Equal((HttpStatusCode.BadRequest, "arr.webhook_payload_invalid"),
            await ArrTestHost.ProblemAsync(await running.HookAsync(instance, created.WebhookSecret, "")));
        var stored = await running.ReadAsync<ArrInstanceData>(await running.SendAsync(HttpMethod.Get, $"{Instances}/{instance}"), HttpStatusCode.OK);
        Assert.Equal(("radarr.test", "HD"), (stored.Name, Assert.Single(stored.Targets).Name));
    }

    /// <summary>The instance echoes the key in every refusal, as a proxy in front of it may do.</summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Api_key_and_webhook_secrets_are_in_no_log_line_problem_or_notice(DatabaseKind kind)
    {
        await using var h = await ArrDeleteHost.StartAsync(kind, postgres);
        var host = h.Host;
        var secret = (string)(await JsonAsync(await host.SendAsync(HttpMethod.Post, $"{Instances}/{h.RadarrId}/webhook-secret")))["webhookSecret"]!;
        await using (var db = await host.ContextAsync())
        {
            db.ExternalPendingActions.Add(new ExternalPendingAction
            {
                ServiceId = h.RadarrId, ActionKind = ArrRows.UnmonitorMovie, Payload = """{"movieId":31}""", CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(Ct);
        }
        h.Scenario.Intercept = _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent($$"""[{"propertyName":"X","errorMessage":"The key {{FakeArrHandler.ApiKey}} is refused"}]""", Encoding.UTF8, "application/json"),
        };
        var answers = new List<string>();
        async Task<HttpStatusCode> AnswerAsync(HttpResponseMessage response)
        {
            answers.Add(await response.Content.ReadAsStringAsync(Ct));
            return response.StatusCode;
        }

        for (var i = 0; i < 3; i++)
            Assert.Equal(new CleanupUnmonitorOutcome(0, 1, 1), await h.Unmonitors.ProcessPendingAsync(Ct));
        Assert.False((await host.Host.Services.ArrSnapshotAsync(ArrApp.Radarr)).Complete);
        Assert.Empty(await host.Host.Services.ArrDatesAsync(ArrApp.Radarr, h.Movies));
        Assert.Equal(HttpStatusCode.OK, await AnswerAsync(await host.SendAsync(HttpMethod.Post, $"{Instances}/{h.RadarrId}/test")));
        Assert.Equal(HttpStatusCode.OK, await AnswerAsync(await host.SendAsync(HttpMethod.Get, Instances)));
        Assert.Equal(HttpStatusCode.OK, await AnswerAsync(await host.SendAsync(HttpMethod.Get, $"{Instances}/{h.RadarrId}")));
        Assert.Equal(HttpStatusCode.BadRequest, await AnswerAsync(await host.SendAsync(HttpMethod.Post, Instances,
            new { kind = "radarr", name = "", baseUrl = "http://radarr.test", apiKey = FakeArrHandler.ApiKey })));
        Assert.Equal(HttpStatusCode.BadRequest, await AnswerAsync(await HookAsync(host, h.RadarrId.ToString(), secret, "{ not json")));
        Assert.Equal(HttpStatusCode.Unauthorized, await AnswerAsync(await HookAsync(host, h.RadarrId.ToString(), secret + "x")));
        h.Arr.Down = true;
        Assert.Equal(HttpStatusCode.OK, await AnswerAsync(await host.SendAsync(HttpMethod.Post, $"{Instances}/{h.RadarrId}/test")));
        Assert.Equal(HttpStatusCode.BadGateway, await AnswerAsync(await host.SendAsync(HttpMethod.Post, $"{Instances}/{h.RadarrId}/targets", Target("HD", null))));

        List<AdminNotice> notices;
        await using (var db = await host.ContextAsync())
            notices = await db.AdminNotices.AsNoTracking().ToListAsync(Ct);
        Assert.Equal([(CleanupErrors.UnmonitorPending, h.RadarrId.ToString("D"))], notices.Select(n => (n.Code, n.Scope)));
        var logged = host.Host.Logs.Events.Select(e => e.Exception?.ToString() ?? "").Concat(host.Host.Logs.RenderedWithProperties()).ToList();
        Assert.Contains(logged, l => l.StartsWith($"*arr instance {h.RadarrId} is Unreachable (\"arr.bad_response\"), ownership snapshot incomplete", StringComparison.Ordinal));
        Assert.Contains(logged, l => l.StartsWith($"*arr instance {h.RadarrId} unavailable (\"arr.bad_response\"), no dateAdded for this scan", StringComparison.Ordinal));
        foreach (var text in answers.Concat(notices.Select(n => n.Message)).Concat(logged))
        {
            Assert.DoesNotContain(FakeArrHandler.ApiKey, text, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, ArrStall.Headers)]
    [InlineData(DatabaseKind.Sqlite, ArrStall.Headers)]
    [InlineData(DatabaseKind.Postgres, ArrStall.Body)]
    [InlineData(DatabaseKind.Sqlite, ArrStall.Body)]
    public async Task An_instance_that_never_finishes_its_answer_is_an_outage_that_deletes_nothing(DatabaseKind kind, object stall)
    {
        var clock = new TimerClock(SnugshelfDbContext.TruncateToMicroseconds(DateTimeOffset.UtcNow));
        await using var h = await ArrDeleteHost.StartSharedAsync(kind, postgres, clock);
        var candidate = await h.CandidateAsync("dune", CleanupScope.MediaVersion, h.Files[511].VersionId);
        h.Arr.Stalls["radarr4k.test"] = (ArrStall)stall;

        var run = h.RunAsync(candidate, CleanupScope.MediaVersion);
        await h.Arr.StalledAsync();
        clock.Advance(CallLimit - TimeSpan.FromMilliseconds(1));
        Assert.False(run.IsCompleted, "The run ended before the limit of one call.");
        clock.Advance(TimeSpan.FromMilliseconds(1));
        var result = await run.WaitAsync(ItemHost.Wait, Ct);

        Assert.Equal((false, CleanupErrors.ArrUnavailable), (result.Succeeded, result.FailedCode));
        Assert.Equal(["GET radarr.test/api/v3/movie", "GET radarr4k.test/api/v3/movie"], h.Requests().Order(StringComparer.Ordinal));
        Assert.True(File.Exists(h.Files[511].Path));
        Assert.True(File.Exists(h.Files[611].Path));
        var row = await h.CandidateRowAsync(candidate);
        Assert.Equal((CleanupCandidateState.Failed, CleanupErrors.ArrUnavailable, "[]"), (row.State, row.LastError, row.FilesDeleted));
        Assert.Empty(await h.Host.NoticesAsync("addon.handler_failed"));
    }

    private static object Target(string name, long? version) => new { name, qualityProfileId = 6, rootFolderPath = "/movies", version };

    private static async Task<JsonNode> JsonAsync(HttpResponseMessage response) => await ServiceFixtureHost.JsonAsync(response);

    private static async Task<(JsonNode Body, string Location)> CreatedAsync(HttpResponseMessage response) =>
        (await ServiceFixtureHost.JsonAsync(response, HttpStatusCode.Created), Assert.Single(response.Headers.GetValues("Location")));

    private static Task<HttpResponseMessage> HookAsync(ItemHost host, string instanceId, string secret, string payload = """{"eventType":"Test"}""")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/hooks/arr/{instanceId}") { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("arr:" + secret)));
        return host.Client.SendAsync(request, Ct);
    }
}
