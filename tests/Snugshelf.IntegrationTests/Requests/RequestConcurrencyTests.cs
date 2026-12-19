using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Arr;

namespace Snugshelf.IntegrationTests.Requests;

/// <summary>
/// Concurrency of the request flow (D146 "Locks", "Sending protocol"): parallel approvals, parallel requests of one title,
/// a timeout after create, cancel during a send and decline of a sent request. Both providers.
/// </summary>
public sealed class RequestConcurrencyTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Movie(string tmdbId) => new { kind = "movie", catalogueId = "tmdb:" + tmdbId, is4K = false };

    /// <summary>The real lock that reports every wait for a key, so a test knows a caller is queued behind a holder.</summary>
    private sealed class WatchedLock : IJobLock
    {
        private readonly InProcessJobLock _inner = new();

        public ConcurrentQueue<string> Waits { get; } = new();

        public Action<string>? OnWait { get; set; }

        public Task<IAsyncDisposable?> TryAcquireAsync(string key, CancellationToken cancellationToken) => _inner.TryAcquireAsync(key, cancellationToken);

        public Task<IAsyncDisposable> AcquireAsync(string key, CancellationToken cancellationToken)
        {
            Waits.Enqueue(key);
            OnWait?.Invoke(key);
            return _inner.AcquireAsync(key, cancellationToken);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_parallel_approvals_send_once_and_the_second_answers_conflict(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        await rig.RadarrAsync();
        var user = await rig.UserAsync("jane");
        var pending = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Movie("603")));
        rig.Arr.Log.Clear();

        var answers = await Task.WhenAll(
            rig.AsAdminAsync(HttpMethod.Post, $"/requests/{pending.Id}/approve", new { version = pending.Version }),
            rig.AsAdminAsync(HttpMethod.Post, $"/requests/{pending.Id}/approve", new { version = pending.Version }));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], answers.Select(a => a.StatusCode).Order());
        Assert.Equal((HttpStatusCode.Conflict, "item.conflict"), await RequestRig.ProblemAsync(answers.Single(a => a.StatusCode == HttpStatusCode.Conflict)));
        Assert.Equal(["POST radarr.test/api/v3/movie"], rig.Writes());
        Assert.Equal(MediaRequestStatus.Sent, (await rig.RowAsync(pending.Id)).Status);

        // A stale version is a conflict, a sent request can neither be approved again nor declined.
        var sent = await rig.RowAsync(pending.Id);
        Assert.Equal((HttpStatusCode.Conflict, "item.conflict"),
            await RequestRig.ProblemAsync(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{pending.Id}/approve", new { version = pending.Version })));
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.InvalidState),
            await RequestRig.ProblemAsync(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{pending.Id}/approve", new { version = sent.Version })));
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.InvalidState),
            await RequestRig.ProblemAsync(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{pending.Id}/decline", new { version = sent.Version, reason = "no" })));
        Assert.Equal(MediaRequestStatus.Sent, (await rig.RowAsync(pending.Id)).Status);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_users_requesting_one_movie_at_once_give_one_request_and_one_duplicate(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        await rig.RadarrAsync();
        var ann = await rig.UserAsync("ann", u => u.AutoApprove = true);
        var ben = await rig.UserAsync("ben", u => u.AutoApprove = true);
        rig.Arr.Log.Clear();

        var answers = await Task.WhenAll(rig.CreateAsync(ann, Movie("603")), rig.CreateAsync(ben, Movie("603")));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], answers.Select(a => a.StatusCode).Order());
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.Duplicate), await RequestRig.ProblemAsync(answers.Single(a => a.StatusCode == HttpStatusCode.Conflict)));
        Assert.Single(await rig.RowsAsync());
        Assert.Equal(["POST radarr.test/api/v3/movie"], rig.Writes());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_users_requesting_seasons_of_one_new_series_at_once_give_one_post_and_one_seasonpass(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        await rig.SonarrAsync();
        rig.Scenario("sonarr.test").Lookups.Add(RequestRig.SeriesLookup(0, 1, 2, 3));
        var ann = await rig.UserAsync("ann", u => u.AutoApprove = true);
        var ben = await rig.UserAsync("ben", u => u.AutoApprove = true);
        rig.Arr.Log.Clear();

        var answers = await Task.WhenAll(
            rig.CreateAsync(ann, new { kind = "show", catalogueId = "tmdb:1399", is4K = false, seasons = new[] { 1 } }),
            rig.CreateAsync(ben, new { kind = "show", catalogueId = "tmdb:1399", is4K = false, seasons = new[] { 2 } }));

        Assert.All(answers, a => Assert.Equal(HttpStatusCode.OK, a.StatusCode));
        Assert.Equal(["POST sonarr.test/api/v3/series", "POST sonarr.test/api/v3/seasonpass"], rig.Writes().Where(w => !w.EndsWith("/command", StringComparison.Ordinal)));
        Assert.Equal([MediaRequestStatus.Sent, MediaRequestStatus.Sent], (await rig.RowsAsync()).Select(r => r.Status));
        Assert.Equal([true, true], rig.Scenario("sonarr.test").Series.Single()!["seasons"]!.AsArray()
            .Where(s => (int)s!["seasonNumber"]! is 1 or 2).Select(s => (bool)s!["monitored"]!));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_post_that_timed_out_after_create_is_found_on_retry_without_a_second_post(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        await rig.RadarrAsync();
        var user = await rig.UserAsync("jane", u => u.AutoApprove = true);
        var scenario = rig.Scenario("radarr.test");
        scenario.TimeoutAfterCreate = true;
        // After the timed-out POST the instance stops answering, so the sender's own second look fails too.
        scenario.Intercept = request =>
        {
            if (request.Method == HttpMethod.Post && request.Path == "/api/v3/movie")
                rig.Arr.DownHosts["radarr.test"] = true;
            return null;
        };
        rig.Arr.Log.Clear();

        var failed = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Movie("603")));
        Assert.Equal((MediaRequestStatus.Failed, RequestErrors.ArrUnreachable), (failed.Status, failed.FailureCode));

        rig.Arr.DownHosts.Clear();
        scenario.Intercept = null;
        var retried = await RequestRig.ReadAsync<RequestView>(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{failed.Id}/retry"));

        Assert.Equal(MediaRequestStatus.Sent, retried.Status);
        Assert.Equal(1, rig.Arr.Log.Count(r => r.Method == HttpMethod.Post && r.Path == "/api/v3/movie"));
        Assert.Equal(9001, ArrRows.EntryOf(await rig.RowAsync(failed.Id)));
        Assert.Single(scenario.Movies);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_admin_cancel_during_a_send_waits_for_it(DatabaseKind kind)
    {
        var watched = new WatchedLock();
        await using var rig = await RequestRig.StartAsync(kind, postgres, s => s.AddSingleton<IJobLock>(watched));
        var (radarr, _) = await rig.RadarrAsync();
        var user = await rig.UserAsync("jane");
        var pending = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Movie("603")));
        var posting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        rig.Scenario("radarr.test").Intercept = request =>
        {
            if (request.Method == HttpMethod.Post && request.Path == "/api/v3/movie")
            {
                posting.TrySetResult();
                release.Wait(Ct);
            }
            return null;
        };
        var send = JobLockKeys.RequestSend(radarr, Snugshelf.Core.Catalogue.CatalogueId.Parse("tmdb:603"));
        var cancelWaits = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var approve = Task.Run(() => rig.AsAdminAsync(HttpMethod.Post, $"/requests/{pending.Id}/approve", new { version = pending.Version }), Ct);
        await posting.Task.WaitAsync(Ct);
        watched.OnWait = key =>
        {
            if (key == send)
                cancelWaits.TrySetResult();
        };
        var cancel = Task.Run(() => rig.AsAdminAsync(HttpMethod.Delete, $"/requests/{pending.Id}"), Ct);
        await cancelWaits.Task.WaitAsync(Ct);

        Assert.False(cancel.IsCompleted);
        Assert.Equal(MediaRequestStatus.Approved, (await rig.RowAsync(pending.Id)).Status);
        release.Set();

        var approved = await RequestRig.ReadAsync<RequestView>(await approve);
        Assert.Equal(MediaRequestStatus.Sent, approved.Status);
        Assert.Equal(HttpStatusCode.NoContent, (await cancel).StatusCode);
        Assert.Empty(await rig.RowsAsync());
        // Both publish after releasing the lock, so only the set of events is fixed.
        Assert.Equal(["cancelled", "pending", "sent"], rig.Events.Where(e => e.RequestId == pending.Id).Select(e => e.Status).Order(StringComparer.Ordinal));
        Assert.Single(rig.Scenario("radarr.test").Movies);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Decline_takes_pending_and_failed_requests_with_a_reason(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        await rig.RadarrAsync();
        var user = await rig.UserAsync("jane");
        var pending = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Movie("603")));
        var failed = await rig.AddRowAsync(user, r => (r.CatalogueKey, r.Status, r.FailureCode) = ("550", MediaRequestStatus.Failed, RequestErrors.ArrRefused));

        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), await RequestRig.ProblemAsync(
            await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{pending.Id}/decline", new { version = pending.Version, reason = new string('x', 501) })));
        var declined = await RequestRig.ReadAsync<RequestView>(
            await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{pending.Id}/decline", new { version = pending.Version, reason = "  Not on our list.  " }));
        Assert.Equal((MediaRequestStatus.Declined, "Not on our list.", (Guid?)rig.AdminId, RequestRig.Start, pending.Version + 1),
            (declined.Status, declined.DeclineReason, declined.DecidedByUserId, declined.DecidedAt!.Value, declined.Version));
        var other = await RequestRig.ReadAsync<RequestView>(
            await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{failed.Id}/decline", new { version = failed.Version, reason = new string('y', 500) }));
        Assert.Equal((MediaRequestStatus.Declined, 500), (other.Status, other.DeclineReason!.Length));
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.InvalidState),
            await RequestRig.ProblemAsync(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{pending.Id}/decline", new { version = declined.Version })));
        Assert.Equal((HttpStatusCode.NotFound, RequestErrors.NotFound),
            await RequestRig.ProblemAsync(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{Guid.CreateVersion7()}/decline", new { version = 0 })));

        // A declined request does not block a new one for the title.
        Assert.Equal(MediaRequestStatus.Pending, (await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Movie("603")))).Status);
    }
}
