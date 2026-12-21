using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Providers.Tmdb;

namespace Snugshelf.Metadata.Tests;

/// <summary>Stored forms and cache sources of provider images (D169 (13)): TMDB paths stay as before, other providers keep keys.</summary>
public sealed class ProviderImageKeysTests
{
    [Theory]
    [InlineData("tmdb", "/abc.jpg", "abc.jpg")]
    [InlineData("tmdb", "abc.jpg", null)]
    [InlineData("tmdb", null, null)]
    [InlineData("bookdb", "p1.png", "p1.png")]
    [InlineData("bookdb", "/p1.png", null)]
    [InlineData("bookdb", "a:b", null)]
    [InlineData("bookdb", "", null)]
    public void The_key_of_a_stored_value(string provider, string? stored, string? expected) =>
        Assert.Equal(expected, ProviderImageKeys.KeyOf(provider, stored));

    [Theory]
    [InlineData("tmdb", "abc.jpg", "/abc.jpg")]
    [InlineData("tmdb", "a/b.jpg", null)]
    [InlineData("bookdb", "p1.png", "p1.png")]
    [InlineData("bookdb", "a/b.png", null)]
    [InlineData("bookdb", null, null)]
    public void The_stored_value_of_a_key(string provider, string? key, string? expected) =>
        Assert.Equal(expected, ProviderImageKeys.StoredOf(provider, key));

    [Fact]
    public void A_person_photo_fits_the_profile_path_column()
    {
        Assert.True(ProviderImageKeys.IsPersonPhoto("bookdb", new string('k', 100)));
        Assert.False(ProviderImageKeys.IsPersonPhoto("bookdb", new string('k', 101)));
        Assert.True(ProviderImageKeys.IsPersonPhoto(TmdbIds.ProviderId, "/abc.jpg"));
        Assert.False(ProviderImageKeys.IsPersonPhoto(TmdbIds.ProviderId, "abc.jpg"));
    }

    [Fact]
    public void Cache_sources_keep_tmdb_paths_and_prefix_other_keys_with_the_provider()
    {
        Assert.Equal(("/abc.jpg", "bookdb:p1.png"), (ProviderImageKeys.CacheSource(TmdbIds.ProviderId, "/abc.jpg"), ProviderImageKeys.CacheSource("bookdb", "p1.png")));
        Assert.Equal(("w185/abc.jpg", "bookdb:normal:p1.png"), (CandidatePosters.CacheKey(TmdbIds.ProviderId, "w185", "/abc.jpg"), CandidatePosters.CacheKey("bookdb", "normal", "p1.png")));
        Assert.Equal(ImageStore.PersonPhotoPathFor("bookdb", "p1.png"), ImageStore.PersonPhotoPathFor(TmdbIds.ProviderId, "bookdb:p1.png"));
        Assert.NotEqual(ImageStore.PersonPhotoPathFor("bookdb", "p1.png"), ImageStore.PersonPhotoPathFor("otherdb", "p1.png"));
    }
}
