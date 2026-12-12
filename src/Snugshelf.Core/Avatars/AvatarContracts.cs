namespace Snugshelf.Core.Avatars;

/// <summary>What an avatar file belongs to; decides the output size, the aspect rule and the file name prefix.</summary>
public enum AvatarTargetKind
{
    /// <summary>A user's avatar: square, 512x512, <c>user-&lt;id&gt;-&lt;sha8&gt;</c>.</summary>
    User,

    /// <summary>The server logo: aspect 1:1 to 4:1, height 128, <c>logo-&lt;sha8&gt;</c>.</summary>
    Logo,

    /// <summary>The preset avatar of an invitation (D155 (o)): processed like <see cref="User"/>, <c>invite-&lt;id&gt;-&lt;sha8&gt;</c>.</summary>
    InvitationPreset,
}

/// <param name="OwnerId">The user or invitation id; <c>null</c> for <see cref="AvatarTargetKind.Logo"/>.</param>
public sealed record AvatarTarget(AvatarTargetKind Kind, Guid? OwnerId = null);

/// <summary>Crop rectangle in source pixels.</summary>
public sealed record AvatarCrop(int X, int Y, int Width, int Height);

/// <summary>Outcome of processing: the new file name below the avatar folder and its aspect, or an error code of <see cref="AvatarErrors"/>.</summary>
public sealed record AvatarResult(string? FileName, double? Aspect, string? ErrorCode)
{
    public static AvatarResult Ok(string fileName, double aspect) => new(fileName, aspect, null);

    public static AvatarResult Fail(string code) => new(null, null, code);
}

/// <summary>Error codes of avatar and logo uploads (D155), shown by the WebUI.</summary>
public static class AvatarErrors
{
    public const string TooLarge = "avatar.too_large";
    public const string UnsupportedType = "avatar.unsupported_type";
    public const string DimensionsTooLarge = "avatar.dimensions_too_large";
    public const string TooManyFrames = "avatar.too_many_frames";
    public const string CropInvalid = "avatar.crop_invalid";
    public const string AspectInvalid = "avatar.aspect_invalid";
    public const string Unreadable = "avatar.unreadable";
    public const string Busy = "avatar.busy";

    public static IReadOnlyList<string> All { get; } =
        [TooLarge, UnsupportedType, DimensionsTooLarge, TooManyFrames, CropInvalid, AspectInvalid, Unreadable, Busy];
}

/// <summary>
/// The avatar folder <c>{Paths:Config}/avatars</c> (D155): validates and crops uploads with FFmpeg (animation kept),
/// copies and deletes files. Callers store the returned file name in their row and delete the replaced file only after
/// their commit. Implementation in <c>Snugshelf.Server/Avatars</c>.
/// </summary>
public interface IAvatarStore
{
    /// <summary>Processes <paramref name="source"/>; without <paramref name="crop"/> the largest centred rectangle of the target aspect.</summary>
    Task<AvatarResult> SaveAsync(AvatarTarget target, Stream source, AvatarCrop? crop, CancellationToken cancellationToken);

    /// <summary>Copies an existing avatar file for another target (invitation preset to the new user), <c>null</c> when it is gone.</summary>
    Task<string?> CopyAsync(string fileName, AvatarTarget target, CancellationToken cancellationToken);

    /// <summary>Full path of an existing file of the folder, <c>null</c> for a foreign name or a missing file.</summary>
    string? Resolve(string? fileName);

    /// <summary>Deletes a file of the folder; a missing file or a foreign name is ignored.</summary>
    void Delete(string? fileName);
}

/// <summary>URLs of user avatars: signed, with a version from the file name, <c>null</c> without an avatar.</summary>
public interface IUserAvatarUrls
{
    string? For(Guid userId, string? avatarFile);
}
