using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.Import;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Addons.VideoUpgrade;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Tests.Shared.Plex;

namespace Snugshelf.IntegrationTests.Import.Plex;

/// <summary>How Plex and plex.tv fail. Each answer repeats the token it was asked with and holds the tokens of the full answer.</summary>
public enum PlexFailure
{
    Unauthorized,
    RateLimited,

    /// <summary>The connection breaks inside the body.</summary>
    Cut,

    /// <summary>The body ends early without an error.</summary>
    Truncated,
}

/// <summary>
/// No token of the source, an account, a signed-in user (which is also the one of the confirmed PIN) or the user's server gets
/// into a log event, an answer or any table (jobs, reports, notices, addon store), while everything works and while every call
/// to Plex fails. Both providers.
/// </summary>
public sealed class PlexTokenFailureTests(PostgresFixture postgres)
{
    private const string UserServerToken = "synthetic-user-server-token-88";

    private static readonly string[] Tokens =
        [PlexScenario.OwnerToken, PlexScenario.HomeToken, PlexScenario.FriendToken, PlexSelfImportTests.UserToken, UserServerToken];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FailureSwitch
    {
        public PlexFailure? Failure { get; set; }

        /// <summary>The Plex server itself answers, only plex.tv and its services fail.</summary>
        public bool OnlyPlexTv { get; set; }
    }

    private sealed class FailingHandler(HttpMessageHandler inner, FailureSwitch now) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var answer = await base.SendAsync(request, cancellationToken);
            if (now.Failure is not { } failure || (now.OnlyPlexTv && request.RequestUri!.Host == PlexFakeServer.Url.Host))
                return answer;
            var sent = request.Headers.TryGetValues("X-Plex-Token", out var values) ? values.Single() : "";
            var body = $"{{\"echo\":\"{sent}\",\"answer\":{await answer.Content.ReadAsStringAsync(cancellationToken)}";
            answer.Dispose();
            return failure switch
            {
                PlexFailure.Unauthorized => new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent(body) },
                PlexFailure.RateLimited => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent(body) },
                PlexFailure.Cut => new HttpResponseMessage(HttpStatusCode.OK) { Content = new CutContent(Encoding.UTF8.GetBytes(body)) },
                _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) },
            };
        }
    }

    /// <summary>Gives its bytes and then breaks like a closed connection.</summary>
    private sealed class CutContent(byte[] bytes) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(bytes);
            throw new IOException("The connection was closed (fake).");
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    public static TheoryData<DatabaseKind, PlexFailure> Failures
    {
        get
        {
            var data = new TheoryData<DatabaseKind, PlexFailure>();
            foreach (var kind in Enum.GetValues<DatabaseKind>())
            {
                foreach (var failure in Enum.GetValues<PlexFailure>())
                    data.Add(kind, failure);
            }
            return data;
        }
    }

    private static string CodeOf(PlexFailure failure) => failure switch
    {
        PlexFailure.Unauthorized => ImportErrors.SourceUnauthorized,
        PlexFailure.RateLimited => ImportErrors.SourceRateLimited,
        PlexFailure.Cut => ImportErrors.SourceUnreachable,
        _ => ImportErrors.SourceBadResponse,
    };

    /// <summary>The watchlist scene with a signed-in user whose server token is not the owner's.</summary>
    private static PlexScenario Scenario()
    {
        var scenario = PlexWatchlistRunTests.Scenario();
        PlexSelfImportTests.SignedInUser(scenario);
        var server = scenario.Server;
        server.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "api/v2/user" && r.Token == PlexScenario.OwnerToken
            ? new PlexResponse(HttpStatusCode.OK, """{"id":1,"uuid":"owner-uuid","title":"Besitzer"}""") : null);
        server.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "api/v2/resources" && r.Token == PlexSelfImportTests.UserToken
            ? new PlexResponse(HttpStatusCode.OK,
                $$"""[{"name":"Wohnzimmer","clientIdentifier":"{{PlexScenario.MachineIdentifier}}","provides":"server","owned":true,"accessToken":"{{UserServerToken}}"}]""")
            : null);
        server.On(r => r.Host == PlexFakeServer.Url.Host && r.Token == UserServerToken && r.Path == "playlists"
            ? new PlexResponse(HttpStatusCode.OK, """{"MediaContainer":{"Metadata":[{"ratingKey":"900","title":"Abendprogramm"}]}}""") : null);
        server.On(r => r.Host == PlexFakeServer.Url.Host && r.Token == UserServerToken && r.Path == "playlists/900/items"
            ? new PlexResponse(HttpStatusCode.OK, """{"MediaContainer":{"Metadata":[{"ratingKey":"9000","guid":"plex://1000000","librarySectionID":1,"type":"movie"}]}}""") : null);
        return scenario;
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task No_token_is_logged_answered_or_stored_when_plex_fails(DatabaseKind kind, PlexFailure failure)
    {
        var scenario = Scenario();
        var now = new FailureSwitch();
        var (host, source) = await PlexExitCriterionTests.StartAsync(kind, postgres, scenario, () => new FailingHandler(scenario.Server.CreateHandler(), now));
        using var database = host.Db;
        await using var app = host.Host;
        var admin = host.AdminId;
        var texts = new List<string>();
        async Task<(HttpStatusCode Status, string? Code)> AskAsync(HttpMethod method, string url, object? body = null)
        {
            using var response = await host.SendAsync(method, url, body);
            var text = await response.Content.ReadAsStringAsync(Ct);
            texts.Add(text);
            return (response.StatusCode, text.StartsWith('{') ? (string?)JsonNode.Parse(text)!["code"] : null);
        }
        async Task<Job> FailedJobAsync(string url, object body)
        {
            var accepted = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, url, body), HttpStatusCode.Accepted);
            return await host.WaitForJobAsync(Guid.Parse((string)accepted["jobId"]!), JobState.Failed);
        }

        var (home, friend) = (await host.AddUserAsync(), await host.AddUserAsync());
        Assert.Equal(HttpStatusCode.OK, (await AskAsync(HttpMethod.Put, $"/import/sources/{source.Id}/accounts", new
        {
            accounts = new[] { new { sourceAccountKey = "1", userId = admin }, new { sourceAccountKey = "1001", userId = home }, new { sourceAccountKey = "1002", userId = friend } },
        })).Status);
        Assert.Equal(ImportRunStatus.Succeeded, (await PlexExitCriterionTests.RunAsync(host, source.Id)).Status);
        await PlexSelfImportTests.RunAsync(host, admin, await PlexSelfImportTests.SignInAsync(host, admin), ["watchlist", "playlists"], PlexScenario.MachineIdentifier);
        var (open, starting) = (await PlexSelfImportTests.SignInAsync(host, admin), await PlexSelfImportTests.SignInAsync(host, admin));
        Assert.Equal(HttpStatusCode.OK, (await AskAsync(HttpMethod.Post, "/self-import/plex/pins")).Status);
        Assert.All(Tokens, t => Assert.Contains(scenario.Server.Requests, r => r.Token == t));

        now.Failure = failure;
        var code = CodeOf(failure);
        Assert.Equal(code, (await AskAsync(HttpMethod.Post, $"/import/sources/{source.Id}/test")).Code);
        Assert.Equal(code, (await AskAsync(HttpMethod.Get, $"/import/sources/{source.Id}/accounts")).Code);
        await AskAsync(HttpMethod.Post, $"/import/sources/{source.Id}/accounts/1002/invite");
        var status = failure == PlexFailure.RateLimited ? HttpStatusCode.TooManyRequests : HttpStatusCode.BadGateway;
        Assert.Equal((status, code), await AskAsync(HttpMethod.Get, "/self-import/plex/pins/4242"));
        Assert.Equal((status, code), await AskAsync(HttpMethod.Post, "/self-import/plex/pins"));
        Assert.Equal((status, code), await AskAsync(HttpMethod.Get, $"/self-import/plex/sessions/{open}/servers"));
        var self = await FailedJobAsync("/self-import/plex/jobs", new { session = starting, parts = new[] { "watchlist", "playlists" }, machineIdentifier = PlexScenario.MachineIdentifier });
        var run = await FailedJobAsync("/import/runs", new ImportRunCreate(source.Id, DryRun: false));
        Assert.Equal((code, code), (self.Error, run.Error));
        await AskAsync(HttpMethod.Get, $"/self-import/jobs/{self.Id}");

        now.OnlyPlexTv = true;
        var partly = await PlexExitCriterionTests.RunAsync(host, source.Id);
        Assert.Equal((ImportRunStatus.Succeeded, code), (partly.Status, partly.Report!.Watchlist!.Error));
        Assert.Equal(["1001", "1002"], partly.Report.AccountsUnavailable.Order(StringComparer.Ordinal));
        await using (var db = await host.ContextAsync())
        {
            await db.ImportSources.ExecuteUpdateAsync(u => u.SetProperty(s => s.ParallelMode, true).SetProperty(s => s.LastSuccessAt, DateTimeOffset.UtcNow.AddYears(-1)), Ct);
            var item = await db.ImportSourceItems.Where(s => s.ItemId != null).Select(s => s.ItemId!.Value).FirstAsync(Ct);
            Assert.Equal(HistorySyncOutcome.Unreachable, Assert.Single(await host.Host.Services.GetRequiredService<IHistorySync>().SyncItemsAsync([item], Ct)).Outcome);
        }
        await AskAsync(HttpMethod.Get, $"/import/runs?importSourceId={source.Id}");
        await AskAsync(HttpMethod.Get, "/import/sources");

        await host.StopAsync();
        texts.AddRange(host.Host.Logs.RenderedWithProperties());
        texts.AddRange(host.Host.Logs.Events.Select(e => e.Exception?.ToString()).OfType<string>());
        var rows = await DatabaseRows.ReadAsync(host.Db);
        Assert.Contains(texts, t => t.Contains(PlexSeams.PlexTvUnavailableLog, StringComparison.Ordinal));
        Assert.Equal(["AddonData"], rows.TablesWith("client-identifier"));
        foreach (var token in Tokens)
        {
            Assert.DoesNotContain(texts, t => t.Contains(token, StringComparison.Ordinal));
            Assert.Empty(rows.TablesWith(token));
        }
        Assert.Empty(rows.TablesWith("addon.handler_failed"));
    }
}
