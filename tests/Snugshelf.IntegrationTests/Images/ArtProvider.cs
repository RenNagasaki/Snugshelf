using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Metadata.Providers;

namespace Snugshelf.IntegrationTests.Images;

/// <summary>
/// A test built-in metadata provider <c>artdb</c> for movies without identity keys: it answers every movie with the
/// images in <see cref="Images"/> (local paths or keys) and one writer credit with person key <c>p1</c> and photo
/// <see cref="Photo"/>, the keys the <c>bookdb</c> fixture uses. Its image source serves <see cref="Png"/> for any key
/// ending in <c>.png</c>, fails for <see cref="DownKey"/> and answers SVG for <see cref="SvgKey"/>.
/// </summary>
internal sealed class ArtProvider : IBuiltInMetadataProvider, IProviderImages
{
    public const string ProviderId = "artdb";
    public const string DownKey = "down.png";
    public const string Writer = "Art Writer";
    public const string Photo = "p1.png";
    public const string SvgKey = "vector.svg";

    /// <summary>The 1x1 PNG the <c>bookdb</c> fixture serves too.</summary>
    public static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");

    public static readonly byte[] Svg = System.Text.Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"1\" height=\"1\"/>");

    private int _downloads;

    public string Id => ProviderId;

    public IReadOnlyList<string> Kinds { get; } = ["movie"];

    public List<MetadataImage> Images { get; } = [];

    IProviderImages? IMetadataProvider.Images => this;

    public IReadOnlyList<string> Sizes { get; } = ["full"];

    public int Downloads => Volatile.Read(ref _downloads);

    public static ArtProvider AddTo(IServiceCollection services)
    {
        var provider = new ArtProvider();
        services.AddSingleton<IBuiltInMetadataProvider>(provider);
        return provider;
    }

    public Task<MetadataMatch?> MatchAsync(MetadataQuery query, CancellationToken cancellationToken) => Task.FromResult<MetadataMatch?>(null);

    public Task<MetadataResult?> GetAsync(MetadataQuery query, CancellationToken cancellationToken) =>
        Task.FromResult<MetadataResult?>(new MetadataResult
        {
            Images = [.. Images],
            Credits = [new MetadataCredit(Writer, MetadataCreditKinds.Writer, null, 0, "p1", Photo)],
        });

    public Task<byte[]?> GetAsync(string key, string size, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _downloads);
        if (key == DownKey)
            throw new ProviderUnavailableException("artdb is down.");
        if (key == SvgKey)
            return Task.FromResult<byte[]?>(Svg);
        return Task.FromResult(key.EndsWith(".png", StringComparison.Ordinal) ? Png : null);
    }
}
