using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Integrations;
using Snugshelf.Integrations.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary>
/// <see cref="IExternalServiceChangeParticipant"/> on instance create, update and delete (D145), with a test participant that
/// asks for <c>cleanup-run</c>: the lock is held before the transaction and released after it, a held lock answers 409
/// <c>cleanup.run_in_progress</c>, a participant code answers 409 with nothing saved, and a name change reaches nobody.
/// </summary>
public sealed class ArrInstanceChangeTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class RecordingParticipant : IExternalServiceChangeParticipant
    {
        public IJobLock? Locks { get; set; }

        public string? Refuse { get; set; }

        public List<ExternalServiceChange> Applied { get; } = [];

        /// <summary>Per call: inside a transaction, and <c>cleanup-run</c> already taken by someone else.</summary>
        public List<(bool InTransaction, bool LockHeld)> Observed { get; } = [];

        public IReadOnlyList<string> LockKeys(ExternalServiceChange change) => [JobLockKeys.CleanupRun];

        public async Task<string?> ApplyAsync(SnugshelfDbContext db, ExternalServiceChange change, DateTimeOffset now, CancellationToken cancellationToken)
        {
            var probe = await Locks!.TryAcquireAsync(JobLockKeys.CleanupRun, cancellationToken);
            if (probe is not null)
                await probe.DisposeAsync();
            Observed.Add((db.Database.CurrentTransaction is not null, probe is null));
            Applied.Add(change);
            return Refuse;
        }
    }

    private async Task<(ArrTestHost Running, RecordingParticipant Participant)> StartAsync(DatabaseKind kind)
    {
        var participant = new RecordingParticipant();
        var running = await ArrTestHost.StartAsync(kind, postgres, s => s.AddSingleton<IExternalServiceChangeParticipant>(participant));
        participant.Locks = running.Host.Services.GetRequiredService<IJobLock>();
        return (running, participant);
    }

    private static (ExternalServiceChangeKind, Guid, string, string, string, string, bool, bool) Change(ExternalServiceChangeKind change, Guid id,
        bool baseUrlChanged = false, bool settingsChanged = false) =>
        (change, id, ArrAddon.AddonId, ArrAddon.Radarr, "request-backend,media-manager", nameof(ContentKind.Movie), baseUrlChanged, settingsChanged);

    private static (ExternalServiceChangeKind, Guid, string, string, string, string, bool, bool) Seen(ExternalServiceChange c) =>
        (c.Change, c.ServiceId, c.AddonId, c.Kind, string.Join(',', c.Points), string.Join(',', c.ContentKinds), c.BaseUrlChanged, c.SettingsChanged);

    private static object Body(string name, string baseUrl, string from, bool? removeEntry = null) =>
        new { name, baseUrl, pathMappings = new[] { new ArrMapping(from, "/media/movies") }, removeEntryAfterDelete = removeEntry };

    private static async Task<bool> FreeAsync(IJobLock locks)
    {
        await using var probe = await locks.TryAcquireAsync(JobLockKeys.CleanupRun, Ct);
        return probe is not null;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Ownership_changes_reach_participants_under_their_lock_and_a_rename_reaches_nobody(DatabaseKind kind)
    {
        var (running, participant) = await StartAsync(kind);
        await using var _ = running;
        var locks = running.Host.Services.GetRequiredService<IJobLock>();

        var created = (await running.CreateInstanceAsync(ArrKind.Radarr, new ArrMapping("/movies", "/media/movies"))).Instance;
        var id = created.Id;
        async Task Put(object body) =>
            Assert.Equal(HttpStatusCode.OK, (await running.SendAsync(HttpMethod.Put, $"/integrations/arr/{id}", body)).StatusCode);

        await Put(Body("Renamed", "http://radarr.test", "/movies"));
        await Put(Body("Renamed", "http://radarr.test", "/films"));
        await Put(Body("Renamed", "http://radarr.test:7878", "/films"));
        await Put(Body("Renamed", "http://radarr.test:7878", "/films", removeEntry: true));
        Assert.Equal(HttpStatusCode.NoContent, (await running.SendAsync(HttpMethod.Delete, $"/integrations/arr/{id}")).StatusCode);

        Assert.Equal(
            [
                Change(ExternalServiceChangeKind.Created, id),
                Change(ExternalServiceChangeKind.Updated, id, settingsChanged: true),
                Change(ExternalServiceChangeKind.Updated, id, baseUrlChanged: true),
                Change(ExternalServiceChangeKind.Updated, id, settingsChanged: true),
                Change(ExternalServiceChangeKind.Deleted, id),
            ],
            participant.Applied.Select(Seen));
        Assert.All(participant.Observed, o => Assert.Equal((true, true), o));
        Assert.True(await FreeAsync(locks));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_held_lock_or_a_participant_code_refuses_the_change_and_saves_nothing(DatabaseKind kind)
    {
        var (running, participant) = await StartAsync(kind);
        await using var _ = running;
        var locks = running.Host.Services.GetRequiredService<IJobLock>();
        var id = (await running.CreateInstanceAsync(ArrKind.Radarr, new ArrMapping("/movies", "/media/movies"))).Instance.Id;
        participant.Applied.Clear();
        async Task<(HttpStatusCode, string)> Refused(HttpMethod method, string url, object? body = null) =>
            await ArrTestHost.ProblemAsync(await running.SendAsync(method, url, body));
        async Task<(int Count, string? BaseUrl)> StoredAsync()
        {
            await using var context = await running.ContextAsync();
            var rows = await context.ExternalServices.AsNoTracking().Select(i => i.BaseUrl).ToListAsync(Ct);
            return (rows.Count, rows.FirstOrDefault());
        }
        var create = new { kind = ArrKind.Radarr, name = "Second", baseUrl = "http://radarr4k.test", apiKey = FakeArrHandler.ApiKey };

        await using (var run = await locks.TryAcquireAsync(JobLockKeys.CleanupRun, Ct))
        {
            Assert.NotNull(run);
            Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.RunInProgress), await Refused(HttpMethod.Put, $"/integrations/arr/{id}", Body("Radarr", "http://other.test", "/movies")));
            Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.RunInProgress), await Refused(HttpMethod.Delete, $"/integrations/arr/{id}"));
            Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.RunInProgress), await Refused(HttpMethod.Post, "/integrations/arr", create));
            // A rename takes no lock and passes while the run holds it.
            Assert.Equal(HttpStatusCode.OK, (await running.SendAsync(HttpMethod.Put, $"/integrations/arr/{id}", Body("Renamed", "http://radarr.test", "/movies"))).StatusCode);
        }
        Assert.Empty(participant.Applied);
        Assert.Equal((1, "http://radarr.test"), await StoredAsync());

        participant.Refuse = ArrErrors.InstanceBusy;
        Assert.Equal((HttpStatusCode.Conflict, ArrErrors.InstanceBusy), await Refused(HttpMethod.Put, $"/integrations/arr/{id}", Body("Radarr", "http://other.test", "/movies")));
        Assert.Equal((HttpStatusCode.Conflict, ArrErrors.InstanceBusy), await Refused(HttpMethod.Delete, $"/integrations/arr/{id}"));
        Assert.Equal((HttpStatusCode.Conflict, ArrErrors.InstanceBusy), await Refused(HttpMethod.Post, "/integrations/arr", create));
        Assert.Equal(3, participant.Applied.Count);
        Assert.Equal((1, "http://radarr.test"), await StoredAsync());
        await using (var context = await running.ContextAsync())
            Assert.Equal(1, await context.SecurityAudits.CountAsync(a => a.Kind == SecurityAuditKind.ArrWebhookSecretIssued, Ct));
        Assert.True(await FreeAsync(locks));
    }
}
