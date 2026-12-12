using Snugshelf.Core.Avatars;

namespace Snugshelf.Server.Avatars;

/// <summary>
/// Image types an upload may have, recognised by their magic bytes, never by name or content type. No WebP: the
/// image's FFmpeg cannot decode animated WebP, and the developer chose GIF for animations (2026-12-12).
/// </summary>
public enum AvatarImageType
{
    Gif,
    Png,
    Jpeg,
}

/// <summary>What ffprobe reports about an upload: displayed size (rotation applied) and the number of frames.</summary>
public sealed record AvatarImageInfo(int Width, int Height, int Frames);

/// <summary>
/// Limits and crop rules of avatar and logo uploads (D155): at most 10 MiB, 4096 px per side, 600 frames and
/// width x height x frames 2.5e9; the crop lies inside the image, square (+-1 px) for users, 1:1 to 4:1 for the logo.
/// </summary>
public static class AvatarRules
{
    public const long MaxBytes = 10L * 1024 * 1024;

    public const int MaxSide = 4096;

    public const int MaxFrames = 600;

    public const long MaxPixelBudget = 2_500_000_000L;

    public const int UserSize = 512;

    public const int LogoHeight = 128;

    public const double MaxLogoAspect = 4;

    private static readonly byte[] Gif87 = "GIF87a"u8.ToArray();
    private static readonly byte[] Gif89 = "GIF89a"u8.ToArray();
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF];

    /// <summary>Bytes <see cref="Sniff"/> needs at least.</summary>
    public const int SniffLength = 12;

    public static AvatarImageType? Sniff(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith(Gif87) || head.StartsWith(Gif89))
            return AvatarImageType.Gif;
        if (head.StartsWith(Png))
            return AvatarImageType.Png;
        if (head.StartsWith(Jpeg))
            return AvatarImageType.Jpeg;
        return null;
    }

    /// <summary>The error code of <see cref="AvatarErrors"/> for an image over a limit, <c>null</c> when it fits.</summary>
    public static string? CheckLimits(AvatarImageInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (info.Width < 1 || info.Height < 1 || info.Frames < 1)
            return AvatarErrors.Unreadable;
        if (info.Width > MaxSide || info.Height > MaxSide)
            return AvatarErrors.DimensionsTooLarge;
        if (info.Frames > MaxFrames || (long)info.Width * info.Height * info.Frames > MaxPixelBudget)
            return AvatarErrors.TooManyFrames;
        return null;
    }

    /// <summary>
    /// The crop to apply: <paramref name="crop"/> when it lies inside the image and has the target's aspect, otherwise an
    /// error code; without a crop the largest centred rectangle of the target aspect.
    /// </summary>
    public static (AvatarCrop? Crop, string? Error) ResolveCrop(AvatarTargetKind kind, AvatarImageInfo info, AvatarCrop? crop)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (crop is null)
            return (DefaultCrop(kind, info.Width, info.Height), null);
        if (crop.X < 0 || crop.Y < 0 || crop.Width < 1 || crop.Height < 1
            || (long)crop.X + crop.Width > info.Width || (long)crop.Y + crop.Height > info.Height)
            return (null, AvatarErrors.CropInvalid);
        return AspectFits(kind, crop.Width, crop.Height) ? (crop, null) : (null, AvatarErrors.AspectInvalid);
    }

    public static bool AspectFits(AvatarTargetKind kind, int width, int height) => kind == AvatarTargetKind.Logo
        ? width + 1 >= height && width - 1 <= MaxLogoAspect * height
        : Math.Abs(width - height) <= 1;

    public static AvatarCrop DefaultCrop(AvatarTargetKind kind, int width, int height)
    {
        if (kind != AvatarTargetKind.Logo || width < height)
        {
            var side = Math.Min(width, height);
            return new AvatarCrop((width - side) / 2, (height - side) / 2, side, side);
        }
        if (width > MaxLogoAspect * height)
        {
            var cropped = (int)(MaxLogoAspect * height);
            return new AvatarCrop((width - cropped) / 2, 0, cropped, height);
        }
        return new AvatarCrop(0, 0, width, height);
    }

    /// <summary>Output size: 512x512 for users and invitations, height 128 with the crop's aspect for the logo.</summary>
    public static (int Width, int Height) OutputSize(AvatarTargetKind kind, AvatarCrop crop)
    {
        ArgumentNullException.ThrowIfNull(crop);
        if (kind != AvatarTargetKind.Logo)
            return (UserSize, UserSize);
        var width = (int)Math.Round(LogoHeight * (double)crop.Width / crop.Height, MidpointRounding.AwayFromZero);
        return (Math.Clamp(width, LogoHeight, (int)(MaxLogoAspect * LogoHeight)), LogoHeight);
    }
}
