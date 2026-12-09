namespace Snugshelf.Core.Media;

/// <summary>Quality class of a version from its ffprobe dimensions (D146).</summary>
public static class VideoQuality
{
    /// <summary>
    /// 4K by width or height, so cropped scope releases (3840x1600) and DCI (4096x1716) count. A version without
    /// dimensions is standard.
    /// </summary>
    public static bool Is4K(int? width, int? height) => width >= 3200 || height >= 2000;
}
