using System.Data.Common;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.Cleanup.ArrDelete;

/// <summary>
/// Work package criterion 9: <c>CleanupAction.DeleteViaManager</c> and <c>CleanupConditionFields.ManagerMonitored</c> are
/// renamed in C# only. A rule created through the API with <c>deleteViaArr</c> and an <c>inArrMonitored</c> condition is
/// stored as <c>DeleteViaArr</c> on rule, run item and candidate, answered as <c>deleteViaArr</c>, matches only monitored
/// episodes and deletes through the owning Sonarr; the open unmonitor is an <c>ExternalPendingAction</c> of kind
/// <c>unmonitor-episode</c> until a later unmonitor succeeds, with the audit <c>Detail.kind</c> <c>Episode</c>.
/// </summary>
public sealed class DeleteViaManagerTests(PostgresFixture postgres)
{
    private const string NeverInTests = "0 0 29 2 *";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<string>> StoredActionsAsync(SnugshelfDbContext db, string table)
    {
        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync(Ct);
        try
        {
            await using DbCommand command = connection.CreateCommand();
            command.CommandText = $"""SELECT "Action" FROM "{table}" """;
            await using var reader = await command.ExecuteReaderAsync(Ct);
            var values = new List<string>();
            while (await reader.ReadAsync(Ct))
                values.Add(reader.GetString(0));
            return values;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_deleteViaArr_rule_on_monitored_episodes_is_stored_answered_and_executed_with_the_pinned_names(DatabaseKind kind)
    {
        await using var h = await ArrDeleteHost.StartAsync(kind, postgres);
        h.Scenario.Episodes.Single(e => (int)e!["id"]! == 4102)!["monitored"] = false;
        var body = JsonNode.Parse($$"""
            {
              "name": "Monitored episodes", "scope": "episode", "action": "deleteViaArr", "graceDays": 0, "schedule": "{{NeverInTests}}",
              "libraryIds": ["{{h.ShowLibrary}}"],
              "conditions": { "group": "and", "children": [ { "field": "inArrMonitored", "op": "=", "value": true } ] }
            }
            """);

        var created = await JsonAsync(await h.Host.SendAsync(HttpMethod.Post, "/cleanup/rules", body), HttpStatusCode.Created);
        var ruleId = created.GetProperty("id").GetGuid();
        Assert.Equal("deleteViaArr", created.GetProperty("action").GetString());
        var read = await JsonAsync(await h.Host.SendAsync(HttpMethod.Get, $"/cleanup/rules/{ruleId}"), HttpStatusCode.OK);
        Assert.Equal("deleteViaArr", read.GetProperty("action").GetString());
        Assert.Equal("inArrMonitored", read.GetProperty("conditions").GetProperty("children")[0].GetProperty("field").GetString());

        // DryRun: the run items carry the action; only the monitored episodes match.
        var dryRun = await h.Host.ReadAsync<JobAccepted>(await h.Host.SendAsync(HttpMethod.Post, $"/cleanup/rules/{ruleId}/run"), HttpStatusCode.Accepted);
        await h.Host.WaitForJobAsync(dryRun.JobId);
        Guid dryRunId;
        await using (var db = await h.Host.ContextAsync())
        {
            dryRunId = await db.CleanupRuns.Where(r => r.RuleId == ruleId && r.DryRun).Select(r => r.Id).SingleAsync(Ct);
            Assert.Equal(["DeleteViaArr"], await StoredActionsAsync(db, "CleanupRule"));
            Assert.Equal(["DeleteViaArr", "DeleteViaArr"], await StoredActionsAsync(db, "CleanupRunItem"));
            Assert.Equal(new[] { h.Items["s1e1"], h.Items["s2e1"] }.Order(), (await db.CleanupRunItems.Select(i => i.ItemId).ToListAsync(Ct)).Order());
        }
        var run = await JsonAsync(await h.Host.SendAsync(HttpMethod.Get, $"/cleanup/runs/{dryRunId}"), HttpStatusCode.OK);
        Assert.Equal(["deleteViaArr", "deleteViaArr"], run.GetProperty("runItems").EnumerateArray().Select(i => i.GetProperty("action").GetString()));

        // Armed run, Sonarr refuses the unmonitor: the files are gone, the duties stay open.
        Assert.False((await JsonAsync(await h.Host.SendAsync(HttpMethod.Post, $"/cleanup/rules/{ruleId}/arm"), HttpStatusCode.OK)).GetProperty("dryRun").GetBoolean());
        h.Scenario.Intercept = r => r.Path == "/api/v3/episode/monitor" ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : null;
        var armed = await h.Host.ReadAsync<JobAccepted>(await h.Host.SendAsync(HttpMethod.Post, $"/cleanup/rules/{ruleId}/run"), HttpStatusCode.Accepted);
        await h.Host.WaitForJobAsync(armed.JobId);

        Assert.Equal(
            ["sonarr DELETE /api/v3/episodefile/411", "sonarr DELETE /api/v3/episodefile/421", "sonarr PUT /api/v3/episode/monitor", "sonarr PUT /api/v3/episode/monitor"],
            h.Writes().Order(StringComparer.Ordinal));
        Assert.False(File.Exists(h.Files[411].Path));
        Assert.False(File.Exists(h.Files[421].Path));
        Assert.True(File.Exists(h.Files[412].Path));
        List<CleanupCandidate> candidates;
        await using (var db = await h.Host.ContextAsync())
        {
            candidates = await db.CleanupCandidates.AsNoTracking().ToListAsync(Ct);
            Assert.Equal(["DeleteViaArr", "DeleteViaArr"], await StoredActionsAsync(db, "CleanupCandidate"));
        }
        Assert.Equal(new[] { h.Items["s1e1"], h.Items["s2e1"] }.Order(), candidates.Select(c => c.ItemId).Order());
        Assert.All(candidates, c => Assert.Equal((CleanupCandidateState.Deleted, CleanupAction.DeleteViaManager), (c.State, c.Action)));
        foreach (var candidate in candidates)
        {
            var listed = await JsonAsync(await h.Host.SendAsync(HttpMethod.Get, $"/cleanup/candidates/{candidate.Id}"), HttpStatusCode.OK);
            Assert.Equal("deleteViaArr", listed.GetProperty("action").GetString());
        }
        var deleted = await h.AuditAsync(CleanupAuditAction.DeletedViaArr);
        Assert.Equal(candidates.Select(c => (Guid?)c.Id).Order(), deleted.Select(a => a.CandidateId).Order());
        Assert.All(deleted, a => Assert.Equal("DeleteViaArr", (string?)JsonNode.Parse(a.Detail)!["action"]));

        var duties = (await h.DutiesAsync()).OrderBy(d => d.Payload, StringComparer.Ordinal).ToList();
        Assert.Equal(
            [
                (h.SonarrId, "unmonitor-episode", new ArrUnmonitorIds(SeriesId: 41, EpisodeIds: [4101])),
                (h.SonarrId, "unmonitor-episode", new ArrUnmonitorIds(SeriesId: 41, EpisodeIds: [4201])),
            ],
            duties.Select(d => (d.ServiceId, d.ActionKind, ArrUnmonitorIds.Parse(d.Payload))),
            UnmonitorComparer.Instance);
        Assert.Equal(candidates.Select(c => (Guid?)c.Id).Order(), duties.Select(d => d.CandidateId).Order());

        // The next unmonitor succeeds: the duties go, the audit names the old kind.
        h.Scenario.Intercept = null;
        Assert.Equal(new Snugshelf.Cleanup.Actions.CleanupUnmonitorOutcome(2, 0, 0), await h.Unmonitors.ProcessPendingAsync(Ct));
        Assert.Empty(await h.DutiesAsync());
        Assert.All(new[] { 4101, 4201 }, id => Assert.False((bool)h.Scenario.Episodes.Single(e => (int)e!["id"]! == id)!["monitored"]!));
        var unmonitored = await h.AuditAsync(CleanupAuditAction.Unmonitored);
        Assert.Equal(2, unmonitored.Count);
        Assert.All(unmonitored, a => Assert.Equal((h.SonarrId.ToString("D"), "Episode"),
            ((string?)JsonNode.Parse(a.Detail)!["arrInstanceId"], (string?)JsonNode.Parse(a.Detail)!["kind"])));
        Assert.DoesNotContain(h.Writes(), w => w.StartsWith("radarr", StringComparison.Ordinal));
        ArrD20.AssertNeverDeletesEntriesWithFiles(h.Arr.Log);
    }

    private sealed class UnmonitorComparer : IEqualityComparer<(Guid, string, ArrUnmonitorIds?)>
    {
        public static readonly UnmonitorComparer Instance = new();

        public bool Equals((Guid, string, ArrUnmonitorIds?) x, (Guid, string, ArrUnmonitorIds?) y) =>
            x.Item1 == y.Item1 && x.Item2 == y.Item2 && x.Item3 is { } a && y.Item3 is { } b
            && (a.MovieId, a.SeriesId, a.SeasonNumber) == (b.MovieId, b.SeriesId, b.SeasonNumber) && (a.EpisodeIds ?? []).SequenceEqual(b.EpisodeIds ?? []);

        public int GetHashCode((Guid, string, ArrUnmonitorIds?) obj) => HashCode.Combine(obj.Item1, obj.Item2);
    }
}
