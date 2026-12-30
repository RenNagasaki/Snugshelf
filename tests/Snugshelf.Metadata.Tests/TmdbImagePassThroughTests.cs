using Snugshelf.Metadata.Images;

namespace Snugshelf.Metadata.Tests;

public sealed class TmdbImagePassThroughTests
{
    [Theory]
    [InlineData("/abc_DEF-1.jpg", true)]
    [InlineData("/abc.png", true)]
    [InlineData("/abc.gif", false)]
    [InlineData("/../abc.jpg", false)]
    [InlineData("/a/b.jpg", false)]
    [InlineData("abc.jpg", false)]
    [InlineData("//evil.example/a.jpg", false)]
    [InlineData("/", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_plain_file_names_are_stored_images(string? path, bool valid) => Assert.Equal(valid, TmdbPassThrough.IsImagePath(path));

    [Theory]
    [InlineData(TmdbImageKind.Poster, "w185 w780")]
    [InlineData(TmdbImageKind.Backdrop, "w300 w780 w1280")]
    [InlineData(TmdbImageKind.Profile, "w185")]
    public void Each_kind_is_signed_only_for_its_sizes(TmdbImageKind kind, string expected) =>
        Assert.Equal(expected.Split(' '), new[] { "w185", "w300", "w780", "w1280", "h632", "original" }.Where(s => TmdbImageSizes.Fits(kind, s)));

    [Fact]
    public void The_route_serves_four_sizes_and_not_the_one_of_person_photos() =>
        Assert.Equal(["w185", "w300", "w780", "w1280"],
            new[] { null, "", "w185", "w300", "w500", "w780", "w1280", "h632", "original" }.Where(TmdbImageSizes.IsKnown));
}
