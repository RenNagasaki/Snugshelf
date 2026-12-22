using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Cleanup.Actions.DeleteViaManager;
using Snugshelf.Cleanup.Managers;
using Snugshelf.Cleanup.Rules;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations.Registries;

namespace Snugshelf.Cleanup.Tests.ArrDelete;

/// <summary>
/// The deletion through media managers without a database: arming, the composite ownership of decision 10, the service
/// set by availability and the rules of stored follow-up actions.
/// </summary>
public sealed class DeleteViaManagerUnitTests
{
    private const string BuiltIn = "snugshelf.arr";
    private const string Addon = "org.example.vault";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A manager whose coverage and snapshot are fixed (system boundary: it asks an external service).</summary>
    private sealed class FakeManager(string contentKind, params ManagerCoverage[] coverage) : IMediaManager
    {
        public List<IReadOnlyList<Guid>> CoverageAsked { get; } = [];

        public IOwnershipSnapshot? Snapshot { get; init; }

        public IReadOnlyList<string> ContentKinds { get; } = [contentKind];

        public IReadOnlyList<ManagerActionKind> ActionKinds { get; init; } = [];

        public Task<IReadOnlyList<ManagerCoverage>> GetCoverageAsync(IReadOnlyList<ServiceRecord> services, string kind, IReadOnlyList<ManagerLibrary> libraries,
            CancellationToken cancellationToken)
        {
            CoverageAsked.Add([.. services.Select(s => s.Id)]);
            return Task.FromResult<IReadOnlyList<ManagerCoverage>>(coverage);
        }

        public Task<IOwnershipSnapshot> LoadSnapshotAsync(IReadOnlyList<ServiceRecord> services, string kind, CancellationToken cancellationToken) =>
            Task.FromResult(Snapshot!);

        public Task<ManagerCallResult<ManagerEntryFiles>> GetEntryFilesAsync(ServiceRecord service, string entryKey, ManagerScope scope, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ManagerCallResult<bool>> DeleteFileAsync(ServiceRecord service, string entryKey, string fileKey, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ManagerCallResult<bool>> RunActionAsync(ServiceRecord service, string actionKind, string payloadJson, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ManagerCallResult<ManagerEntryRemoval>> RemoveEntryAfterDeleteAsync(ServiceRecord service, string entryKey, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FixedSnapshot(bool complete, params ManagerServiceState[] services) : IOwnershipSnapshot
    {
        public OwnershipResult Answer { get; init; } = OwnershipResult.None;

        public bool Complete => complete;

        public IReadOnlyList<ManagerServiceState> Services => services;

        public Task<IReadOnlyList<OwnershipResult>> ResolveAsync(IReadOnlyList<OwnershipQuery> queries, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<OwnershipResult>>([.. queries.Select(_ => Answer)]);

        public bool? IsMonitored(Guid serviceId, string entryKey) => entryKey == "7";

        public Task<ManagerCallResult<IReadOnlyList<ManagerMonitorState>>> GetMonitoredAsync(Guid serviceId, IReadOnlyList<ManagerMonitorRef> references,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FixedManagers(Dictionary<(string, string), IMediaManager> managers) : IMediaManagers
    {
        public IMediaManager? For(string addonId, string kind) => managers.GetValueOrDefault((addonId, kind));

        public ServiceRecord Record(ExternalService row) =>
            new(row.Id, row.Kind, row.Name, row.BaseUrl, row.Settings, [.. row.Points.Split(',', StringSplitOptions.RemoveEmptyEntries)],
                row.SecretEncrypted is not null, row.WebhookSecretHash is not null, row.Version);
    }

    private static ExternalService Row(string addonId, string kind, string points = "request-backend,media-manager") =>
        new() { AddonId = addonId, Kind = kind, Name = kind + "-" + Guid.NewGuid().ToString("N")[..4], BaseUrl = "http://x.test", SecretEncrypted = "k", Points = points };

    /// <summary>
    /// A frozen registry with the built-in <c>radarr</c> (movie) and the addon kind <c>vault</c> (series); the addon is
    /// available only with <paramref name="addonEnabled"/>.
    /// </summary>
    private static ManagerServiceSet Set(IReadOnlyList<ExternalService> rows, IMediaManager radarr, IMediaManager vault, bool addonEnabled = true)
    {
        var registry = new MediaManagerRegistry();
        registry.Freeze(
        [
            new ServicePointInfo(BuiltIn, "radarr", ServicePoints.All, [ExternalContentKinds.Movie], true, []),
            new ServicePointInfo(Addon, "vault", [ServicePoints.MediaManager], [ExternalContentKinds.Series], false, []),
        ]);
        var managers = new FixedManagers(new() { [(BuiltIn, "radarr")] = radarr, [(Addon, "vault")] = vault });
        var none = new HashSet<string>(StringComparer.Ordinal);
        var snapshot = new ServiceSnapshot(none, addonEnabled ? new HashSet<string>(StringComparer.Ordinal) { Addon } : none);
        return ManagerServiceSet.Build(rows, registry, managers, snapshot);
    }

    private static Library Library(string type = "movies") => new() { Name = "l", Type = type };

    private static Task<string?> ArmAsync(ManagerServiceSet set, params (Library Library, string? ContentKind)[] libraries) =>
        ManagerOwnership.CheckArmAsync(set, libraries, [], Ct);

    [Fact]
    public async Task Arming_needs_a_service_covering_every_library_of_the_rule()
    {
        Library a = Library(), b = Library();
        var radarr = Row(BuiltIn, "radarr");
        var rows = new[] { radarr };
        var series = new FakeManager(ExternalContentKinds.Series);
        string movie = ExternalContentKinds.Movie;

        Assert.Null(await ArmAsync(Set(rows, new FakeManager(movie, new(a.Id, [radarr.Id], true), new(b.Id, [radarr.Id], true)), series), (a, movie), (b, movie)));
        // A covering service decides even when another service of the kind did not answer.
        Assert.Null(await ArmAsync(Set(rows, new FakeManager(movie, new ManagerCoverage(a.Id, [radarr.Id], false)), series), (a, movie)));
        Assert.Equal(CleanupErrors.RuleArrMissing,
            await ArmAsync(Set(rows, new FakeManager(movie, new(a.Id, [radarr.Id], true), new(b.Id, [], true)), series), (a, movie), (b, movie)));
        // Not covered and a service silent: unknown, so retryable rather than missing.
        Assert.Equal(CleanupErrors.ArrUnavailable,
            await ArmAsync(Set(rows, new FakeManager(movie, new(a.Id, [radarr.Id], true), new(b.Id, [], false)), series), (a, movie), (b, movie)));
        // A library that is certainly not covered wins over one that cannot be told.
        Assert.Equal(CleanupErrors.RuleArrMissing,
            await ArmAsync(Set(rows, new FakeManager(movie, new(a.Id, [], false), new(b.Id, [], true)), series), (a, movie), (b, movie)));
        // No answer for the library counts as not told; a type without a content kind (clips) is never managed.
        Assert.Equal(CleanupErrors.ArrUnavailable, await ArmAsync(Set(rows, new FakeManager(movie), series), (a, movie)));
        Assert.Equal(CleanupErrors.RuleArrMissing, await ArmAsync(Set(rows, new FakeManager(movie), series), (Library("clips"), null)));
    }

    [Fact]
    public async Task Arming_asks_each_manager_once_per_content_kind_with_only_its_services_and_skips_a_manager_without_services()
    {
        Library movies = Library(), shows = Library("shows");
        var radarr = Row(BuiltIn, "radarr");
        var vault = Row(Addon, "vault", "media-manager");
        var radarrManager = new FakeManager(ExternalContentKinds.Movie, new ManagerCoverage(movies.Id, [radarr.Id], true));
        var vaultManager = new FakeManager(ExternalContentKinds.Series, new ManagerCoverage(shows.Id, [vault.Id], true));

        Assert.Null(await ArmAsync(Set([radarr, vault], radarrManager, vaultManager), (movies, ExternalContentKinds.Movie), (shows, ExternalContentKinds.Series)));
        Assert.Equal([radarr.Id], Assert.Single(radarrManager.CoverageAsked));
        Assert.Equal([vault.Id], Assert.Single(vaultManager.CoverageAsked));

        var unused = new FakeManager(ExternalContentKinds.Series, new ManagerCoverage(shows.Id, [vault.Id], true));
        Assert.Equal(CleanupErrors.RuleArrMissing, await ArmAsync(Set([radarr], radarrManager, unused), (shows, ExternalContentKinds.Series)));
        Assert.Empty(unused.CoverageAsked);
    }

    [Fact]
    public async Task Arming_answers_manager_unavailable_for_a_manager_row_without_its_manager_or_an_unserved_content_kind()
    {
        Library movies = Library(), shows = Library("shows");
        var radarr = Row(BuiltIn, "radarr");
        var vault = Row(Addon, "vault", "media-manager");
        var radarrManager = new FakeManager(ExternalContentKinds.Movie, new ManagerCoverage(movies.Id, [radarr.Id], true));
        var vaultManager = new FakeManager(ExternalContentKinds.Series);

        // The disabled addon's row blocks even a rule on movies only, before any manager is asked.
        Assert.Equal(CleanupErrors.RuleManagerUnavailable,
            await ArmAsync(Set([radarr, vault], radarrManager, vaultManager, addonEnabled: false), (movies, ExternalContentKinds.Movie)));
        Assert.Empty(radarrManager.CoverageAsked);
        // Without the addon no available manager serves series.
        Assert.Equal(CleanupErrors.RuleManagerUnavailable,
            await ArmAsync(Set([radarr], radarrManager, vaultManager, addonEnabled: false), (shows, ExternalContentKinds.Series)));
        // A row without the media manager point is no manager row and blocks nothing.
        Assert.Null(await ArmAsync(Set([radarr, Row(Addon, "vault", "request-backend")], radarrManager, vaultManager, addonEnabled: false),
            (movies, ExternalContentKinds.Movie)));
    }

    [Fact]
    public void The_service_set_splits_manager_rows_by_availability()
    {
        var radarr = Row(BuiltIn, "radarr");
        var vault = Row(Addon, "vault", "media-manager");
        var unregistered = Row(Addon, "gone", "media-manager");
        var backendOnly = Row(Addon, "shop", "request-backend");
        var radarrManager = new FakeManager(ExternalContentKinds.Movie);
        var vaultManager = new FakeManager(ExternalContentKinds.Series);

        var enabled = Set([radarr, vault, unregistered, backendOnly], radarrManager, vaultManager);
        var found = enabled.Find(radarr.Id)!;
        Assert.Equal((BuiltIn, "radarr", true), (found.AddonId, found.Record.Kind, found.Record.HasSecret));
        Assert.Same(radarrManager, found.Manager);
        Assert.Equal([ServicePoints.MediaManager], enabled.Find(vault.Id)!.Record.Points);
        Assert.Null(enabled.Find(backendOnly.Id));
        Assert.Equal([(unregistered.Id, false, ManagerServiceSet.UnavailableCode)], enabled.Unavailable.Select(s => (s.ServiceId, s.Answered, s.Code)));
        Assert.Equal(new[] { radarr.Id, vault.Id, unregistered.Id }.Order(), enabled.Names.Keys.Order());
        var serving = Assert.Single(enabled.Serving(ExternalContentKinds.Series));
        Assert.Same(vaultManager, serving.Manager);
        Assert.Equal([vault.Id], serving.Services.Select(r => r.Id));

        var disabled = Set([radarr, vault], radarrManager, vaultManager, addonEnabled: false);
        Assert.Null(disabled.Find(vault.Id));
        Assert.Equal([vault.Id], disabled.Unavailable.Select(s => s.ServiceId));
        Assert.False(disabled.Serves(ExternalContentKinds.Series));
        Assert.True(disabled.Serves(ExternalContentKinds.Movie));
    }

    public static TheoryData<string, string, bool, string> CombineCases() => new()
    {
        { "owned", "", false, "owned:a" },
        { "owned", "none", false, "owned:a" },
        { "owned", "unknown", false, "owned:a" },
        { "owned", "", true, "owned:a" },
        { "owned", "owned-b", false, "ambiguous" },
        { "owned", "ambiguous", false, "ambiguous" },
        { "ambiguous", "", false, "ambiguous" },
        { "ambiguous", "unknown", true, "ambiguous" },
        { "unknown", "none", false, "unknown" },
        { "none", "none", true, "unknown" },
        { "none", "", true, "unknown" },
        { "none", "none", false, "none" },
        { "", "", false, "none" },
    };

    [Theory]
    [MemberData(nameof(CombineCases))]
    public void Ownership_across_managers_follows_decision_10(string first, string second, bool unavailableRows, string expected)
    {
        Guid a = Guid.CreateVersion7(), b = Guid.CreateVersion7();
        OwnershipResult? Parse(string value) => value switch
        {
            "owned" => OwnershipResult.Owned(a, "1", "11"),
            "owned-b" => OwnershipResult.Owned(b, "2"),
            "none" => OwnershipResult.None,
            "ambiguous" => OwnershipResult.Ambiguous,
            "unknown" => OwnershipResult.Unknown,
            _ => null,
        };
        var answers = new[] { Parse(first), Parse(second) }.OfType<OwnershipResult>().ToList();

        var result = ManagerOwnershipSnapshot.Combine(answers, unavailableRows);

        var shown = result.Status == OwnershipStatus.Owned
            ? $"owned:{(result.ServiceId == a ? "a" : "b")}"
            : result.Status.ToString().ToLowerInvariant();
        Assert.Equal(expected, shown);
        if (result.Status == OwnershipStatus.Owned)
            Assert.Equal(("1", "11"), (result.EntryKey, result.FileKey));
    }

    [Fact]
    public async Task The_composite_snapshot_is_complete_only_with_every_manager_complete_and_no_manager_row_without_its_manager()
    {
        var radarr = Row(BuiltIn, "radarr");
        var vault = Row(Addon, "vault", "media-manager");
        var complete = new FixedSnapshot(true, new ManagerServiceState(radarr.Id, true)) { Answer = OwnershipResult.Owned(radarr.Id, "7") };
        var movie = ExternalContentKinds.Movie;
        var query = new OwnershipQuery("/movies/a.mkv", new Dictionary<string, string>());

        var clean = await ManagerOwnership.LoadSnapshotAsync(Set([radarr], new FakeManager(movie) { Snapshot = complete }, new FakeManager(ExternalContentKinds.Series)), movie, Ct);
        Assert.True(clean.Complete);
        Assert.Equal([(radarr.Id, true)], clean.Services.Select(s => (s.ServiceId, s.Answered)));
        Assert.Equal((true, (bool?)null), (clean.IsMonitored(radarr.Id, "7"), clean.IsMonitored(vault.Id, "7")));

        var blocked = await ManagerOwnership.LoadSnapshotAsync(
            Set([radarr, vault], new FakeManager(movie) { Snapshot = complete }, new FakeManager(ExternalContentKinds.Series), addonEnabled: false), movie, Ct);
        Assert.False(blocked.Complete);
        Assert.Equal([(radarr.Id, true), (vault.Id, false)], blocked.Services.Select(s => (s.ServiceId, s.Answered)));
        Assert.Equal(vault.Name, blocked.NameOf(vault.Id));
        // An exact owner by an available service stays owned; the action refuses anyway because the snapshot is incomplete.
        Assert.Equal(OwnershipStatus.Owned, (await blocked.ResolveAsync([query], Ct))[0].Status);

        var silent = new FixedSnapshot(false, new ManagerServiceState(radarr.Id, false, "arr.unreachable")) { Answer = OwnershipResult.Unknown };
        var incomplete = await ManagerOwnership.LoadSnapshotAsync(Set([radarr], new FakeManager(movie) { Snapshot = silent }, new FakeManager(ExternalContentKinds.Series)), movie, Ct);
        Assert.False(incomplete.Complete);
        Assert.Equal(OwnershipStatus.Unknown, (await incomplete.ResolveAsync([query], Ct))[0].Status);
    }

    [Fact]
    public void Stored_actions_dispatch_by_the_declared_kinds_and_audit_the_managers_detail_name()
    {
        var manager = new FakeManager(ExternalContentKinds.Series) { ActionKinds = [new ManagerActionKind("unmonitor-episode", "Episode")] };

        Assert.True(ManagerActions.Declares(manager, "unmonitor-episode"));
        Assert.False(ManagerActions.Declares(manager, "unmonitor-series"));
        Assert.Equal("Episode", ManagerActions.DetailName(manager, "unmonitor-episode"));
        Assert.Equal("unmonitor-series", ManagerActions.DetailName(manager, "unmonitor-series"));
        Assert.Equal("unmonitor-movie", ManagerActions.DetailName(null, "unmonitor-movie"));
        Assert.True(ManagerActions.IsDone(ManagerCallResult<bool>.Ok(true)));
        Assert.True(ManagerActions.IsDone(ManagerCallResult<bool>.EntryNotFound()));
        Assert.False(ManagerActions.IsDone(ManagerCallResult<bool>.Unavailable(CleanupErrors.ArrMismatch)));
    }
}
