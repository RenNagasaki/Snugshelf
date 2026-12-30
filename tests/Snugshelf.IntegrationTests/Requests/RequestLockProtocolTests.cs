using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.Integrations.Requests;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Requests;

/// <summary>
/// The request lock protocol (scope 6 of the plan "Neutral core tables", D146 (4)): <c>request-title</c> keeps one open
/// request per title and quality across services, <c>request-send</c> per service, the re-resolve under the locks with
/// start-over and the 409 after three rounds, and the send that skips a moved service. Two Radarr services, A
/// (<c>radarr.test</c>, default standard target) and B (<c>radarr2.test</c>, a standard target). Both providers.
/// </summary>
public sealed class RequestLockProtocolTests(PostgresFixture postgres)
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(60);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly CatalogueId Matrix = CatalogueId.Parse("tmdb:603");

    private sealed class Probe : IRequestLockProbe
    {
        public Func<RequestLockProbeContext, Task>? AfterResolve { get; set; }

        public Func<RequestLockProbeContext, Task>? BeforeInsert { get; set; }

        public Task AfterResolveAsync(RequestLockProbeContext context, CancellationToken cancellationToken) => AfterResolve?.Invoke(context) ?? Task.CompletedTask;

        public Task BeforeInsertAsync(RequestLockProbeContext context, CancellationToken cancellationToken) => BeforeInsert?.Invoke(context) ?? Task.CompletedTask;
    }

    private sealed record Services(Guid A, Guid TargetA, Guid B, Guid TargetB);

    private static async Task<Services> TwoRadarrsAsync(RequestRig rig)
    {
        var (a, targetA) = await rig.RadarrAsync();
        var b = await rig.InstanceAsync(ArrApp.Radarr, "radarr2.test");
        var targetB = await rig.TargetAsync(b, new { name = "B HD", qualityProfileId = 6, rootFolderPath = "/movies" });
        return new Services(a, targetA, b, targetB);
    }

    /// <summary>Makes <paramref name="target"/> the only standard movie default, as an admin moving the default would.</summary>
    private static async Task MoveDefaultAsync(RequestRig rig, Guid target)
    {
        await using var db = await rig.ContextAsync();
        var movies = db.ExternalServiceTargets.Where(t => t.ContentKind == ExternalContentKinds.Movie && t.Quality == ExternalQuality.Standard);
        await movies.ExecuteUpdateAsync(u => u.SetProperty(t => t.IsDefault, false).SetProperty(t => t.Version, t => t.Version + 1), Ct);
        await movies.Where(t => t.Id == target).ExecuteUpdateAsync(u => u.SetProperty(t => t.IsDefault, true), Ct);
    }

    private static object Movie(Guid? targetId = null) => new { kind = "movie", catalogueId = Matrix.ToString(), is4K = false, targetId };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_creates_of_one_title_to_two_services_give_one_request_and_one_duplicate(DatabaseKind kind)
    {
        var probe = new Probe();
        WaitSignalingJobLock? waits = null;
        await using var rig = await RequestRig.StartAsync(kind, postgres, s =>
        {
            s.AddSingleton<IRequestLockProbe>(probe);
            waits = TestHost.SignalLockWaits(s);
        });
        var services = await TwoRadarrsAsync(rig);
        var ann = await rig.UserAsync("ann", u => u.CanRequestAdvanced = true);
        var ben = await rig.UserAsync("ben", u => u.CanRequestAdvanced = true);
        var title = JobLockKeys.RequestTitle(DiscoverKind.Movie, Matrix);
        var inserts = 0;
        var secondAtInsert = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // The first create holds its locks before the insert until the second waits for one; without request-title the
        // second reaches its own insert instead and both write.
        probe.BeforeInsert = async context =>
        {
            if (Interlocked.Increment(ref inserts) == 1)
                await Task.WhenAny(waits!.WaitingAsync(title), secondAtInsert.Task).WaitAsync(Guard, Ct);
            else
                secondAtInsert.TrySetResult();
        };
        rig.Arr.Log.Clear();

        var answers = await Task.WhenAll(rig.CreateAsync(ann, Movie()), rig.CreateAsync(ben, Movie(services.TargetB)));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], answers.Select(a => a.StatusCode).Order());
        Assert.Equal((HttpStatusCode.Conflict, RequestErrors.Duplicate), await RequestRig.ProblemAsync(answers.Single(a => a.StatusCode == HttpStatusCode.Conflict)));
        var row = Assert.Single(await rig.RowsAsync());
        Assert.Equal(MediaRequestStatus.Pending, row.Status);
        Assert.Contains(title, waits!.Waits);
        Assert.Empty(rig.Writes());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_create_whose_default_moves_to_another_service_before_the_lock_sends_to_the_new_service(DatabaseKind kind)
    {
        var probe = new Probe();
        await using var rig = await RequestRig.StartAsync(kind, postgres, s => s.AddSingleton<IRequestLockProbe>(probe));
        var services = await TwoRadarrsAsync(rig);
        var user = await rig.UserAsync("jane", u => u.AutoApprove = true);
        var resolves = 0;
        probe.AfterResolve = async context =>
        {
            if (context.Operation == RequestLockOperation.Create && Interlocked.Increment(ref resolves) == 1)
                await MoveDefaultAsync(rig, services.TargetB);
        };
        rig.Arr.Log.Clear();

        var created = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Movie()));

        Assert.Equal((MediaRequestStatus.Sent, (Guid?)services.TargetB, 2), (created.Status, created.TargetId, resolves));
        Assert.Equal((Guid?)services.B, (await rig.RowAsync(created.Id)).ServiceId);
        Assert.Equal(["POST radarr2.test/api/v3/movie"], rig.Writes());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_create_whose_default_moves_on_every_round_answers_conflict_after_three_rounds_and_writes_nothing(DatabaseKind kind)
    {
        var probe = new Probe();
        await using var rig = await RequestRig.StartAsync(kind, postgres, s => s.AddSingleton<IRequestLockProbe>(probe));
        var services = await TwoRadarrsAsync(rig);
        var user = await rig.UserAsync("jane", u => u.AutoApprove = true);
        var resolves = 0;
        var inserts = 0;
        probe.AfterResolve = context =>
            MoveDefaultAsync(rig, Interlocked.Increment(ref resolves) % 2 == 1 ? services.TargetB : services.TargetA);
        probe.BeforeInsert = _ =>
        {
            Interlocked.Increment(ref inserts);
            return Task.CompletedTask;
        };
        rig.Arr.Log.Clear();

        var answer = await rig.CreateAsync(user, Movie());

        Assert.Equal((HttpStatusCode.Conflict, "item.conflict"), await RequestRig.ProblemAsync(answer));
        Assert.Equal((RequestService.MaxServiceRounds, 0), (resolves, inserts));
        Assert.Empty(await rig.RowsAsync());
        Assert.Empty(rig.Arr.Log);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_retry_whose_target_now_resolves_to_another_service_sends_there(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var services = await TwoRadarrsAsync(rig);
        var user = await rig.UserAsync("jane", u => u.AutoApprove = true);
        rig.Arr.DownHosts["radarr.test"] = true;
        var failed = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Movie()));
        Assert.Equal((MediaRequestStatus.Failed, (Guid?)services.TargetA), (failed.Status, failed.TargetId));
        Assert.Equal(HttpStatusCode.NoContent, (await rig.AsAdminAsync(HttpMethod.Delete, $"/integrations/arr/targets/{services.TargetA}")).StatusCode);
        await MoveDefaultAsync(rig, services.TargetB);
        rig.Arr.Log.Clear();

        var retried = await RequestRig.ReadAsync<RequestView>(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{failed.Id}/retry"));

        Assert.Equal((MediaRequestStatus.Sent, (Guid?)null, "B HD", true), (retried.Status, retried.TargetId, retried.TargetName, retried.TargetFallback));
        Assert.Equal((Guid?)services.B, (await rig.RowAsync(failed.Id)).ServiceId);
        Assert.Equal(["POST radarr2.test/api/v3/movie"], rig.Writes());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_send_whose_service_moved_after_the_lock_makes_no_arr_call_and_stays_approved(DatabaseKind kind)
    {
        var probe = new Probe();
        await using var rig = await RequestRig.StartAsync(kind, postgres, s => s.AddSingleton<IRequestLockProbe>(probe));
        var services = await TwoRadarrsAsync(rig);
        var user = await rig.UserAsync("jane");
        var approved = await rig.AddRowAsync(user, r => (r.CatalogueKey, r.Title, r.Status) = ("603", "The Matrix", MediaRequestStatus.Approved));
        var sends = 0;
        probe.AfterResolve = async context =>
        {
            if (context.Operation == RequestLockOperation.Send && Interlocked.Increment(ref sends) == 1)
                await MoveDefaultAsync(rig, services.TargetB);
        };
        var requests = rig.Running.Host.Services.GetRequiredService<IRequestService>();
        rig.Arr.Log.Clear();

        Assert.Equal(MediaRequestStatus.Approved, await requests.ResendAsync(approved.Id, Ct));

        Assert.Empty(rig.Arr.Log);
        var row = await rig.RowAsync(approved.Id);
        Assert.Equal((MediaRequestStatus.Approved, approved.Version, (Guid?)null), (row.Status, row.Version, row.ServiceId));

        Assert.Equal(MediaRequestStatus.Sent, await requests.ResendAsync(approved.Id, Ct));
        Assert.Equal(["POST radarr2.test/api/v3/movie"], rig.Writes());
        Assert.Equal((Guid?)services.B, (await rig.RowAsync(approved.Id)).ServiceId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Cancel_waits_only_for_the_send_lock_of_its_service_and_an_approve_without_season_change_takes_no_title_lock(DatabaseKind kind)
    {
        WaitSignalingJobLock? waits = null;
        await using var rig = await RequestRig.StartAsync(kind, postgres, s => waits = TestHost.SignalLockWaits(s));
        var (radarr, _) = await rig.RadarrAsync();
        var user = await rig.UserAsync("jane");
        var orphan = await rig.AddRowAsync(user, r => (r.CatalogueKey, r.Title, r.Is4K) = ("603", "The Matrix", true));
        var pending = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, Movie()));
        var send = JobLockKeys.RequestSend(radarr, Matrix);
        var title = JobLockKeys.RequestTitle(DiscoverKind.Movie, Matrix);

        // With the title lock held elsewhere, a cancel of a 4K request without any 4K target and an approve of a movie
        // (no seasons) both finish without waiting for it.
        var titleHeld = await waits!.AcquireAsync(title, Ct);
        var both = Task.WhenAll(
            rig.AsAdminAsync(HttpMethod.Delete, $"/requests/{orphan.Id}"),
            rig.AsAdminAsync(HttpMethod.Post, $"/requests/{pending.Id}/approve", new { version = pending.Version }));
        var first = await Task.WhenAny(both, waits.WaitingAsync(title)).WaitAsync(Guard, Ct);
        await titleHeld.DisposeAsync();
        Assert.Same(both, first);
        var (cancelled, approved) = ((await both)[0], (await both)[1]);
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        Assert.Equal(MediaRequestStatus.Sent, (await RequestRig.ReadAsync<RequestView>(approved)).Status);

        // A cancel of a request whose target resolves to A waits for the send lock of A.
        var held = await waits.AcquireAsync(send, Ct);
        var cancel = Task.Run(() => rig.AsAdminAsync(HttpMethod.Delete, $"/requests/{pending.Id}"), Ct);
        await waits.WaitingAsync(send).WaitAsync(Guard, Ct);
        Assert.False(cancel.IsCompleted);
        await held.DisposeAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await cancel).StatusCode);
        Assert.Empty(await rig.RowsAsync());
    }
}
