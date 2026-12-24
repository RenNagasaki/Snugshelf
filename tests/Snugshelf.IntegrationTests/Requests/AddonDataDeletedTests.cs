using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.Integrations.Requests;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Requests;

/// <summary>
/// The final failure <c>addon.data_deleted</c> (plan m8-addon-install T6b, WP "delete data" step 1): a <c>Failed</c> request
/// whose service an addon data deletion removed stays so through the sync and the resend, approve and retry answer 409
/// <c>addon.data_deleted</c> before any other check (also in the locked re-read), the title can be requested again, other
/// failure codes keep approve and retry. <see cref="FakeRequestBackend"/> as the request backend, both providers.
/// </summary>
public sealed class AddonDataDeletedTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly (HttpStatusCode, string) Refused = (HttpStatusCode.Conflict, RequestErrors.DataDeleted);

    private sealed class Probe : IRequestLockProbe
    {
        public Func<RequestLockProbeContext, Task>? AfterResolve { get; set; }

        public Task AfterResolveAsync(RequestLockProbeContext context, CancellationToken cancellationToken) => AfterResolve?.Invoke(context) ?? Task.CompletedTask;

        public Task BeforeInsertAsync(RequestLockProbeContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static (Guid, MediaRequestStatus, long, string?, Guid?, Guid?) Snapshot(MediaRequest r) =>
        (r.Id, r.Status, r.Version, r.FailureCode, r.ServiceId, r.TargetId);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_data_deleted_request_stays_failed_through_sync_approve_retry_and_resend_and_the_title_can_be_requested_again(DatabaseKind kind)
    {
        var shop = new FakeRequestBackend();
        await using var rig = await RequestRig.StartAsync(kind, postgres, s => FakeRequestBackend.Register(s, shop));
        var (service, targets) = await rig.ShopServiceAsync(ExternalContentKinds.Movie);
        var user = await rig.UserAsync("jane");
        var deleted = await rig.AddRowAsync(user, r =>
            (r.CatalogueKey, r.Title, r.Status, r.FailureCode, r.ServiceId, r.TargetId) =
            ("603", "The Matrix", MediaRequestStatus.Failed, RequestErrors.DataDeleted, null, null));
        var unreachable = await rig.AddRowAsync(user, r =>
            (r.CatalogueKey, r.Status, r.FailureCode, r.TargetId) = ("550", MediaRequestStatus.Failed, RequestErrors.ArrUnreachable, targets[0]));
        var refused = await rig.AddRowAsync(user, r =>
            (r.CatalogueKey, r.Status, r.FailureCode, r.TargetId) = ("680", MediaRequestStatus.Failed, "shop_down", targets[0]));
        var before = Snapshot(await rig.RowAsync(deleted.Id));

        var synced = await rig.Sync.RunAsync(Ct);

        Assert.Equal((0, 0), (synced.Resent, synced.Failed));
        Assert.Equal(before, Snapshot(await rig.RowAsync(deleted.Id)));

        // Checked first: a stale version and a target choice do not change the answer.
        Assert.Equal(Refused, await RequestRig.ProblemAsync(
            await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{deleted.Id}/approve", new { version = deleted.Version })));
        Assert.Equal(Refused, await RequestRig.ProblemAsync(
            await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{deleted.Id}/approve", new { version = deleted.Version + 5, targetId = targets[0] })));
        Assert.Equal(Refused, await RequestRig.ProblemAsync(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{deleted.Id}/retry")));
        var requests = rig.Running.Host.Services.GetRequiredService<IRequestService>();
        Assert.Equal(MediaRequestStatus.Failed, await requests.ResendAsync(deleted.Id, Ct));
        Assert.Equal(before, Snapshot(await rig.RowAsync(deleted.Id)));
        Assert.Empty(shop.Sent);
        Assert.Empty(rig.Events);

        // The final failure no longer counts as open: the same title is accepted again as a new request.
        var again = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, new { kind = "movie", catalogueId = "tmdb:603", is4K = false }));
        Assert.Equal(MediaRequestStatus.Pending, again.Status);
        Assert.Equal(
            [(deleted.Id, MediaRequestStatus.Failed), (again.Id, MediaRequestStatus.Pending)],
            (await rig.RowsAsync()).Where(r => r.CatalogueKey == "603").OrderBy(r => r.Id != deleted.Id).Select(r => (r.Id, r.Status)));

        // Other failure codes keep retry and approve.
        var retried = await RequestRig.ReadAsync<RequestView>(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{unreachable.Id}/retry"));
        var approved = await RequestRig.ReadAsync<RequestView>(
            await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{refused.Id}/approve", new { version = refused.Version }));
        Assert.Equal((MediaRequestStatus.Sent, (string?)null, MediaRequestStatus.Sent, (string?)null),
            (retried.Status, retried.FailureCode, approved.Status, approved.FailureCode));
        Assert.Equal(["550", "680"], shop.Sent.Select(c => c.CatalogueKey));
        Assert.Equal((service, service), ((await rig.RowAsync(unreachable.Id)).ServiceId, (await rig.RowAsync(refused.Id)).ServiceId));
        Assert.Equal(before, Snapshot(await rig.RowAsync(deleted.Id)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_deletion_between_the_read_and_the_locks_is_refused_in_the_locked_re_read(DatabaseKind kind)
    {
        var shop = new FakeRequestBackend();
        var probe = new Probe();
        await using var rig = await RequestRig.StartAsync(kind, postgres, s =>
        {
            FakeRequestBackend.Register(s, shop);
            s.AddSingleton<IRequestLockProbe>(probe);
        });
        var (_, targets) = await rig.ShopServiceAsync(ExternalContentKinds.Movie);
        var user = await rig.UserAsync("jane");
        var toApprove = await rig.AddRowAsync(user, r =>
            (r.CatalogueKey, r.Status, r.FailureCode, r.TargetId) = ("603", MediaRequestStatus.Failed, "shop_down", targets[0]));
        var toRetry = await rig.AddRowAsync(user, r =>
            (r.CatalogueKey, r.Status, r.FailureCode, r.TargetId) = ("550", MediaRequestStatus.Failed, "shop_down", targets[0]));
        // The addon data deletion marks the row after the unlocked read; Version stays, so only the code check can refuse.
        probe.AfterResolve = async context =>
        {
            await using var db = await rig.ContextAsync();
            await db.MediaRequests.Where(r => r.Id == context.RequestId!.Value)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.FailureCode, RequestErrors.DataDeleted), Ct);
        };

        Assert.Equal(Refused, await RequestRig.ProblemAsync(
            await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{toApprove.Id}/approve", new { version = toApprove.Version })));
        Assert.Equal(Refused, await RequestRig.ProblemAsync(await rig.AsAdminAsync(HttpMethod.Post, $"/requests/{toRetry.Id}/retry")));

        Assert.Equal(
            [(toApprove.Id, MediaRequestStatus.Failed, toApprove.Version, RequestErrors.DataDeleted), (toRetry.Id, MediaRequestStatus.Failed, toRetry.Version, RequestErrors.DataDeleted)],
            (await rig.RowsAsync()).OrderBy(r => r.CatalogueKey == "550").Select(r => (r.Id, r.Status, r.Version, r.FailureCode!)));
        Assert.Empty(shop.Sent);
    }
}
