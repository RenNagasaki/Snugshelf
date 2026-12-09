using Snugshelf.Core.Media;

namespace Snugshelf.Core.Tests.Media;

public sealed class VideoQualityTests
{
    [Theory]
    [InlineData(3840, 2160, true)]
    [InlineData(3840, 1600, true)]
    [InlineData(4096, 1716, true)]
    [InlineData(3200, 1340, true)]
    [InlineData(3199, 1999, false)]
    [InlineData(2560, 2000, true)]
    [InlineData(2560, 1440, false)]
    [InlineData(1920, 1080, false)]
    [InlineData(1920, 800, false)]
    [InlineData(1280, 720, false)]
    [InlineData(null, null, false)]
    [InlineData(null, 2160, true)]
    [InlineData(3840, null, true)]
    [InlineData(null, 1080, false)]
    public void Is4K_by_width_or_height(int? width, int? height, bool expected) =>
        Assert.Equal(expected, VideoQuality.Is4K(width, height));
}
