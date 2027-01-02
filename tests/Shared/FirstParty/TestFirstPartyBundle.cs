using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Org.BouncyCastle.Crypto.Parameters;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Server.Addons.FirstParty;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Packages;
using Snugshelf.Server.Tests.Addons.Packages;

namespace Snugshelf.Tests.Shared.FirstParty;

/// <summary>
/// The first-party bundle of the test hosts: addon output folders packed once into a folder of this test process,
/// signed with a test key and read once by the real <see cref="FirstPartyBundle"/>, at the first host that asks.
/// <see cref="Default"/> holds the addons of <c>tests/Shared/FirstPartyBundle.targets</c>.
/// </summary>
internal sealed class TestFirstPartyBundle : IFirstPartyBundle
{
    private static readonly Ed25519PrivateKeyParameters SigningKey = TestPackages.Key(60);
    private static readonly Lazy<string> ProcessFolder = new(CreateProcessFolder);

    private readonly IReadOnlyList<string> _addonFolders;
    private readonly Lazy<Task<FirstPartyBundleContents>> _contents;

    public TestFirstPartyBundle(IReadOnlyList<string> addonFolders)
    {
        _addonFolders = addonFolders;
        _contents = new(() => Task.Run(BuildAsync));
    }

    /// <summary>What <c>TestHost</c> and <c>SnugshelfFactory</c> register before a test's own services.</summary>
    public static TestFirstPartyBundle Default { get; } = new(BundledAddonPaths.All);

    /// <summary>The opt-out: an image without first-party packages.</summary>
    public static TestFirstPartyBundle Empty { get; } = new([]);

    /// <summary>The addon folders of <see cref="Default"/> except <paramref name="addonId"/>.</summary>
    public static IReadOnlyList<string> FoldersWithout(string addonId) => [.. BundledAddonPaths.All.Where(f => AddonId(f) != addonId)];

    public Task<FirstPartyBundleContents> ReadAsync(CancellationToken cancellationToken) => _contents.Value.WaitAsync(cancellationToken);

    /// <summary>Writes a bundle as the image has it: the public half of <paramref name="key"/> and the packages by file name.</summary>
    public static void Write(string folder, Ed25519PrivateKeyParameters key, IEnumerable<(string FileName, byte[] Content)> packages)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, FirstPartyBundle.KeyFile), TestPackages.PublicKey(key));
        foreach (var (fileName, content) in packages)
            File.WriteAllBytes(Path.Combine(folder, fileName), content);
    }

    private async Task<FirstPartyBundleContents> BuildAsync()
    {
        if (_addonFolders.Count == 0)
            return FirstPartyBundleContents.Empty;
        var folder = Path.Combine(ProcessFolder.Value, Guid.NewGuid().ToString("N"));
        Write(folder, SigningKey, _addonFolders.Select(f => (AddonId(f) + ".snugaddon", TestPackages.Build(f, new TestPackageOptions { SigningKey = SigningKey }))));
        var contents = await new FirstPartyBundle(folder, NullLogger<FirstPartyBundle>.Instance).ReadAsync(CancellationToken.None);
        // The server only skips a bad package; here every test would then run without the addon.
        if (contents.Packages.Count != _addonFolders.Count)
            throw new InvalidOperationException($"The test bundle holds {contents.Packages.Count} of {_addonFolders.Count} addons: "
                + string.Join("; ", contents.Invalid.Select(i => $"{i.FileName}: {i.Reason}")));
        return contents;
    }

    private static string AddonId(string addonFolder)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(addonFolder, AddonContentDigest.ManifestFile)));
        return manifest.RootElement.GetProperty("id").GetString()!;
    }

    private static string CreateProcessFolder()
    {
        var folder = Directory.CreateTempSubdirectory($"snugshelf-first-party-{Environment.ProcessId}-").FullName;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Directory.Delete(folder, recursive: true);
        return folder;
    }
}

internal static class FirstPartyBundleServices
{
    /// <summary>Replaces the host's first-party bundle; the last call wins.</summary>
    public static IServiceCollection UseFirstPartyBundle(this IServiceCollection services, IFirstPartyBundle bundle) =>
        services.Replace(ServiceDescriptor.Singleton(bundle));
}

/// <summary>The HTTP clients of <c>snugshelf.tmdb</c> (TMDB, AniList, the anime mapping download), <c>snugshelf.arr</c> (Sonarr, Radarr) and <c>snugshelf.plex</c> (Plex, plex.tv).</summary>
internal static class TestFirstPartyClients
{
    private static readonly string[] TmdbClients = ["tmdb", "images", "anilist", "anime-mapping"];

    public static readonly string Arr = AddonHttpClients.NameOf("snugshelf.arr", "arr");

    public static readonly string Plex = AddonHttpClients.NameOf("snugshelf.plex", "plex");

    public static string NameOf(string client) => AddonHttpClients.NameOf(ReservedProviders.TmdbAddonId, client);

    /// <summary>Every request of these clients fails at once; a handler set later for a client wins.</summary>
    public static IServiceCollection AddOfflineFirstPartyClients(this IServiceCollection services)
    {
        foreach (var client in TmdbClients.Select(NameOf).Append(Arr).Append(Plex))
            services.AddHttpClient(client).ConfigurePrimaryHttpMessageHandler(() => new OfflineHandler());
        return services;
    }

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("Tests reach no network."));
    }
}
