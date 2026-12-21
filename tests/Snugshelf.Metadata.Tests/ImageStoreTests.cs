using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Providers.Tmdb;

namespace Snugshelf.Metadata.Tests;

public sealed class ImageStoreTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly DirectoryInfo _cache = Directory.CreateTempSubdirectory("snugshelf-cache");
    private readonly ImageStore _store;

    public ImageStoreTests()
    {
        var settings = new SnugshelfSettings();
        settings.Paths.Cache = _cache.FullName;
        _store = new ImageStore(settings, NullLogger<ImageStore>.Instance);
    }

    public void Dispose() => _cache.Delete(recursive: true);

    [Theory]
    [InlineData(null, 1920)]
    [InlineData(0, 1920)]
    [InlineData(1, 160)]
    [InlineData(160, 160)]
    [InlineData(161, 320)]
    [InlineData(500, 640)]
    [InlineData(1280, 1280)]
    [InlineData(1500, 1920)]
    [InlineData(5000, 1920)]
    public void Widths_round_up_to_the_fixed_set(int? requested, int expected) => Assert.Equal(expected, ImageStore.NormalizeWidth(requested));

    [Fact]
    public async Task Stored_image_gets_blurhash_and_fixed_sizes()
    {
        var item = Guid.CreateVersion7();
        var stored = await _store.StoreAsync(item, ImageKind.Poster, "https://example.org/p.jpg", TestImages.Png(800, 400), Ct);

        Assert.NotNull(stored);
        Assert.Equal(28, stored.BlurHash.Length);
        Assert.Equal('L', stored.BlurHash[0]);
        Assert.Equal(ImageStore.RelativePathFor(item, ImageKind.Poster, "https://example.org/p.jpg"), stored.Path);

        var small = await _store.GetSizedAsync(stored.Path, 300, ImageOutputFormat.Webp, Ct);
        using (var decoded = SKBitmap.Decode(small))
            Assert.Equal((320, 160), (decoded.Width, decoded.Height));
        var large = await _store.GetSizedAsync(stored.Path, 1920, ImageOutputFormat.Jpeg, Ct);
        using (var decoded = SKBitmap.Decode(large))
            Assert.Equal((800, 400), (decoded.Width, decoded.Height));
        Assert.EndsWith("-320.webp", small, StringComparison.Ordinal);

        _store.Delete([stored.Path]);
        Assert.False(_store.Exists(stored.Path));
        Assert.False(File.Exists(small));
        Assert.False(File.Exists(large));
    }

    [Fact]
    public async Task Not_an_image_is_skipped()
    {
        Assert.Null(await _store.StoreAsync(Guid.CreateVersion7(), ImageKind.Poster, "x", "<html>nope</html>"u8.ToArray(), Ct));
        Assert.Empty(Directory.EnumerateFiles(_cache.FullName, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Missing_original_gives_null()
    {
        Assert.Null(await _store.GetSizedAsync(ImageStore.RelativePathFor(Guid.CreateVersion7(), ImageKind.Poster, "gone"), 320, ImageOutputFormat.Webp, Ct));
    }

    [Fact]
    public async Task Person_photos_are_addressed_by_profile_path_and_their_blurhash_is_readable_again()
    {
        var stored = await _store.StorePersonPhotoAsync(TmdbIds.ProviderId, "/abc.jpg", TestImages.Png(200, 300), Ct);

        Assert.NotNull(stored);
        Assert.Equal(ImageStore.PersonPhotoPathFor(TmdbIds.ProviderId, "/abc.jpg"), stored.Path);
        Assert.Matches("^people/[0-9a-f]{16}$", stored.Path);
        Assert.NotEqual(stored.Path, ImageStore.PersonPhotoPathFor(TmdbIds.ProviderId, "/abd.jpg"));
        Assert.Equal(stored.BlurHash, await _store.BlurHashOfAsync(stored.Path, Ct));
        var sized = await _store.GetSizedAsync(stored.Path, 150, ImageOutputFormat.Webp, Ct);
        using (var decoded = SKBitmap.Decode(sized))
            Assert.Equal((160, 240), (decoded.Width, decoded.Height));
        Assert.Equal(Path.Combine(_store.Root, ImageStore.SizesFolder, stored.Path + "-160.webp"), sized);
    }

    [Fact]
    public async Task A_person_photo_that_is_no_image_is_not_stored_and_a_missing_one_has_no_blurhash()
    {
        Assert.Null(await _store.StorePersonPhotoAsync(TmdbIds.ProviderId, "/abc.jpg", "<html>nope</html>"u8.ToArray(), Ct));
        Assert.Empty(Directory.EnumerateFiles(_cache.FullName, "*", SearchOption.AllDirectories));
        Assert.Null(await _store.BlurHashOfAsync(ImageStore.PersonPhotoPathFor(TmdbIds.ProviderId, "/abc.jpg"), Ct));
    }

    [Fact]
    public void Paths_outside_the_cache_are_refused()
    {
        // Delete schluckt nur Ein-/Ausgabefehler, ein Pfad außerhalb des Caches bleibt unberührt.
        var outside = Path.Combine(_cache.Parent!.FullName, "outside-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(outside, "keep");
        try
        {
            _store.Delete(["../" + Path.GetFileName(outside)]);
            Assert.True(File.Exists(outside));
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public void Uniform_image_encodes_its_color_as_dc()
    {
        using var bitmap = new SKBitmap(16, 16);
        bitmap.Erase(new SKColor(255, 0, 0));

        var hash = BlurHash.Encode(bitmap);

        Assert.Equal(28, hash.Length);
        Assert.Equal("L", hash[..1]);
        // DC = sRGB (255, 0, 0) = 16711680 in vier Base83-Stellen.
        Assert.Equal("TI:j", hash[2..6]);
    }
}
