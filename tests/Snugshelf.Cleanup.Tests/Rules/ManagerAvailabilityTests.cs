using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Cleanup.Managers;
using Snugshelf.Cleanup.Rules;
using Snugshelf.Cleanup.Runs;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations.Registries;

namespace Snugshelf.Cleanup.Tests.Rules;

/// <summary>
/// When a rule that depends on manager ownership cannot be served (decision 10 of <c>m8-ext-requests-managers</c>): the one
/// rule behind the start step, the arm refusal for <c>managerMonitored</c> and the matcher.
/// </summary>
public sealed class ManagerAvailabilityTests
{
    private const string BuiltIn = "snugshelf.arr";
    private const string Addon = "org.example.vault";

    /// <summary>A manager no test calls: availability is decided from the registry and the rows alone.</summary>
    private sealed class SilentManager(string contentKind) : IMediaManager
    {
        public IReadOnlyList<string> ContentKinds { get; } = [contentKind];

        public IReadOnlyList<ManagerActionKind> ActionKinds { get; } = [];

        public Task<IReadOnlyList<ManagerCoverage>> GetCoverageAsync(IReadOnlyList<ServiceRecord> services, string kind, IReadOnlyList<ManagerLibrary> libraries,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IOwnershipSnapshot> LoadSnapshotAsync(IReadOnlyList<ServiceRecord> services, string kind, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ManagerCallResult<ManagerEntryFiles>> GetEntryFilesAsync(ServiceRecord service, string entryKey, ManagerScope scope, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ManagerCallResult<bool>> DeleteFileAsync(ServiceRecord service, string entryKey, string fileKey, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ManagerCallResult<bool>> RunActionAsync(ServiceRecord service, string actionKind, string payloadJson, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ManagerCallResult<ManagerEntryRemoval>> RemoveEntryAfterDeleteAsync(ServiceRecord service, string entryKey, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FixedManagers(Dictionary<(string, string), IMediaManager> managers) : IMediaManagers
    {
        public IMediaManager? For(string addonId, string kind) => managers.GetValueOrDefault((addonId, kind));

        public ServiceRecord Record(ExternalService row) =>
            new(row.Id, row.Kind, row.Name, row.BaseUrl, row.Settings, [.. row.Points.Split(',', StringSplitOptions.RemoveEmptyEntries)],
                row.SecretEncrypted is not null, row.WebhookSecretHash is not null, row.Version);
    }

    private static ExternalService Row(string addonId, string kind, string points = "media-manager") =>
        new() { AddonId = addonId, Kind = kind, Name = kind, BaseUrl = "http://x.test", SecretEncrypted = "k", Points = points };

    /// <summary>The built-in <c>radarr</c> serves movies only; the addon kind <c>vault</c> serves series while the addon is available.</summary>
    private static ManagerServiceSet Set(IReadOnlyList<ExternalService> rows, bool addonAvailable)
    {
        var registry = new MediaManagerRegistry();
        registry.Freeze(
        [
            new ServicePointInfo(BuiltIn, "radarr", [ServicePoints.MediaManager], [ExternalContentKinds.Movie], true, []),
            new ServicePointInfo(Addon, "vault", [ServicePoints.MediaManager], [ExternalContentKinds.Series], false, []),
        ]);
        var managers = new FixedManagers(new()
        {
            [(BuiltIn, "radarr")] = new SilentManager(ExternalContentKinds.Movie),
            [(Addon, "vault")] = new SilentManager(ExternalContentKinds.Series),
        });
        var none = new HashSet<string>(StringComparer.Ordinal);
        return ManagerServiceSet.Build(rows, registry, managers,
            new ServiceSnapshot(none, addonAvailable ? new HashSet<string>(StringComparer.Ordinal) { Addon } : none));
    }

    [Fact]
    public void A_content_kind_no_available_manager_serves_blocks_and_a_type_without_one_does_not()
    {
        var withoutAddon = Set([Row(BuiltIn, "radarr")], addonAvailable: false);

        Assert.False(withoutAddon.Blocks([ExternalContentKinds.Movie]));
        Assert.True(withoutAddon.Blocks([ExternalContentKinds.Movie, ExternalContentKinds.Series]));
        Assert.False(withoutAddon.Blocks([null, ExternalContentKinds.Movie]));
        Assert.False(withoutAddon.Blocks([]));
        // The addon serves series even without a row of its own.
        Assert.False(Set([Row(BuiltIn, "radarr")], addonAvailable: true).Blocks([ExternalContentKinds.Series]));
    }

    [Fact]
    public void A_manager_row_without_its_manager_blocks_every_content_kind()
    {
        var vaultRow = Row(Addon, "vault");
        var unavailable = Set([Row(BuiltIn, "radarr"), vaultRow], addonAvailable: false);

        Assert.Equal([vaultRow.Id], unavailable.Unavailable.Select(s => s.ServiceId));
        Assert.True(unavailable.Blocks([ExternalContentKinds.Movie]));
        Assert.True(unavailable.Blocks([]));
        Assert.False(Set([Row(BuiltIn, "radarr"), vaultRow], addonAvailable: true).Blocks([ExternalContentKinds.Movie]));
        // A row of the addon without the point is no manager row and blocks nothing.
        Assert.False(Set([Row(Addon, "vault", "request-backend")], addonAvailable: false).Blocks([ExternalContentKinds.Movie]));
    }
}
