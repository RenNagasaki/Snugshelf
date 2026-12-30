using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Integrations.Registries;

namespace Snugshelf.IntegrationTests.Addons.ArrUpgrade;

/// <summary>
/// Stands for the built-in Sonarr and Radarr services of the previous image: the same addon id, service kinds, content
/// kinds and action kinds, but nothing that calls an instance.
/// </summary>
internal static class PreviousArrServices
{
    public static void Add(IServiceCollection services)
    {
        services.AddSingleton<IBuiltInRequestBackend>(new FakeBuiltInBackend("snugshelf.arr", "sonarr"));
        services.AddSingleton<IBuiltInRequestBackend>(new FakeBuiltInBackend("snugshelf.arr", "radarr"));
        services.AddSingleton<IBuiltInMediaManager>(new Manager("sonarr", ServiceRules.Series,
            [new("unmonitor-episode", "Episode"), new("unmonitor-season", "Season"), new("unmonitor-series", "Series")]));
        services.AddSingleton<IBuiltInMediaManager>(new Manager("radarr", ServiceRules.Movie, [new("unmonitor-movie", "Movie")]));
    }

    private sealed class Manager(string kind, string contentKind, IReadOnlyList<ManagerActionKind> actions) : IBuiltInMediaManager
    {
        public string AddonId => "snugshelf.arr";

        public string Kind => kind;

        public IReadOnlyList<string> ContentKinds => [contentKind];

        public IReadOnlyList<ManagerActionKind> ActionKinds => actions;

        public Task<IReadOnlyList<ManagerCoverage>> GetCoverageAsync(IReadOnlyList<ServiceRecord> services, string contentKind,
            IReadOnlyList<ManagerLibrary> libraries, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IOwnershipSnapshot> LoadSnapshotAsync(IReadOnlyList<ServiceRecord> services, string contentKind, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ManagerCallResult<ManagerEntryFiles>> GetEntryFilesAsync(ServiceRecord service, string entryKey, ManagerScope scope,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ManagerCallResult<bool>> DeleteFileAsync(ServiceRecord service, string entryKey, string fileKey, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ManagerCallResult<bool>> RunActionAsync(ServiceRecord service, string actionKind, string payloadJson, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ManagerCallResult<ManagerEntryRemoval>> RemoveEntryAfterDeleteAsync(ServiceRecord service, string entryKey,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
