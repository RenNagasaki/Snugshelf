namespace Snugshelf.Metadata.Home;

/// <summary>Values of the per-user carousel choice (D152, <c>homeCarousel.mode</c>) and of the <c>featured</c> hub's <c>mode</c>.</summary>
public static class HomeCarouselModes
{
    public const string Newest = "newest";

    public const string Random = "random";

    public static bool IsValid(string? mode) => mode is Newest or Random;
}
