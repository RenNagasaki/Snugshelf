using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Metadata;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>
/// The file-reading metadata provider <c>fullfiles</c> (contract 1.4.0, decision 17) for series: a show and its seasons
/// from <see cref="SidecarName"/> in the show folder, an episode from <c>&lt;file without extension&gt;</c><see cref="EpisodeSidecarSuffix"/>
/// next to its file. Its person keys belong to <c>fullmeta</c> (<see cref="KeyOwner"/>). In mode
/// <see cref="FullMetaState.FilesThrows"/> every call throws.
/// </summary>
public sealed class FullFilesProvider(FullMetaState state) : IMetadataProvider
{
    public const string Id = "fullfiles";
    public const string SidecarName = "fullfiles.json";
    public const string EpisodeSidecarSuffix = ".fullfiles.json";

    // Own options: JsonSerializerOptions.Default caches addon types process-wide and keeps the load context alive.
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public IReadOnlyList<string> Kinds { get; } = ["show", "season", "episode"];

    public bool ReadsFiles => true;

    public string? KeyOwner => FullMetadataProvider.Id;

    public Task<MetadataMatch?> MatchAsync(MetadataQuery query, CancellationToken cancellationToken) => Task.FromResult<MetadataMatch?>(null);

    public async Task<MetadataResult?> GetAsync(MetadataQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        Behave();
        if (query.Kind == "show" && query.Folders.Count > 0)
            return (await ReadAsync<FullFilesSidecar>(Path.Combine(query.Folders[0], SidecarName), cancellationToken))?.Show?.ToResult();
        if (query.Kind == "episode" && query.Files.Count > 0)
        {
            var file = query.Files[0];
            var sidecar = Path.Combine(Path.GetDirectoryName(file)!, Path.GetFileNameWithoutExtension(file) + EpisodeSidecarSuffix);
            return (await ReadAsync<FullFilesEntry>(sidecar, cancellationToken))?.ToResult();
        }
        return null;
    }

    public async Task<MetadataResult?> GetSeasonFromFilesAsync(MetadataQuery query, int seasonNumber, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        Behave();
        if (query.Folders.Count == 0)
            return null;
        var sidecar = await ReadAsync<FullFilesSidecar>(Path.Combine(query.Folders[0], SidecarName), cancellationToken);
        return sidecar?.Seasons?.GetValueOrDefault(seasonNumber.ToString(CultureInfo.InvariantCulture))?.ToResult();
    }

    private void Behave()
    {
        if (state.Mode == FullMetaState.FilesThrows)
            throw new InvalidOperationException("fullfiles is switched to fail.");
    }

    private static async Task<T?> ReadAsync<T>(string path, CancellationToken cancellationToken)
        where T : class
    {
        if (!File.Exists(path))
            return null;
        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, cancellationToken);
    }

    internal static void Register(IAddonBuilder builder) => builder.AddMetadataProvider<FullFilesProvider>(Id);
}

/// <summary>The show sidecar: the show's entry and the season entries by season number.</summary>
public sealed record FullFilesSidecar(FullFilesEntry? Show, IReadOnlyDictionary<string, FullFilesEntry>? Seasons);

/// <summary>One item in a sidecar: title, summary, external ids and actors with their <c>fullmeta</c> person keys.</summary>
public sealed record FullFilesEntry(string? Title, string? Summary, IReadOnlyDictionary<string, string>? Ids, IReadOnlyList<FullFilesActor>? Actors)
{
    public MetadataResult ToResult() => new()
    {
        Title = Title,
        Summary = Summary,
        ExternalIds = Ids ?? new Dictionary<string, string>(),
        Credits = [.. (Actors ?? []).Select((a, i) => new MetadataCredit(a.Name, MetadataCreditKinds.Actor, null, i, a.PersonKey))],
    };
}

public sealed record FullFilesActor(string Name, string PersonKey);
