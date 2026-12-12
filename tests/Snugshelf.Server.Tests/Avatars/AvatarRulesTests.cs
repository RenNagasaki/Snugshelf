using Snugshelf.Core.Avatars;
using Snugshelf.Server.Avatars;

namespace Snugshelf.Server.Tests.Avatars;

/// <summary>Limits, crop and aspect rules, magic bytes and file names of avatar uploads (D155), without FFmpeg.</summary>
public sealed class AvatarRulesTests
{
    [Theory]
    [InlineData(new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 1, 0 }, AvatarImageType.Gif)]
    [InlineData(new byte[] { 0x47, 0x49, 0x46, 0x38, 0x37, 0x61, 1, 0 }, AvatarImageType.Gif)]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, AvatarImageType.Png)]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10 }, AvatarImageType.Jpeg)]
    public void Magic_bytes_decide_the_type(byte[] head, AvatarImageType expected) =>
        Assert.Equal(expected, AvatarRules.Sniff(head));

    [Theory]
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 1, 2, 3, 4, 0x57, 0x41, 0x56, 0x45 })]
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 1, 2, 3, 4, 0x57, 0x45, 0x42, 0x50 })]
    [InlineData(new byte[] { 0x3C, 0x73, 0x76, 0x67, 0x20, 0x78 })]
    [InlineData(new byte[] { 0x47, 0x49, 0x46 })]
    [InlineData(new byte[0])]
    public void Other_bytes_have_no_type(byte[] head) => Assert.Null(AvatarRules.Sniff(head));

    [Theory]
    [InlineData(4096, 4096, 1, null)]
    [InlineData(4097, 10, 1, AvatarErrors.DimensionsTooLarge)]
    [InlineData(10, 4097, 1, AvatarErrors.DimensionsTooLarge)]
    [InlineData(10, 10, 600, null)]
    [InlineData(10, 10, 601, AvatarErrors.TooManyFrames)]
    [InlineData(4096, 4096, 149, null)]
    [InlineData(4096, 4096, 150, AvatarErrors.TooManyFrames)]
    [InlineData(0, 10, 1, AvatarErrors.Unreadable)]
    [InlineData(10, 10, 0, AvatarErrors.Unreadable)]
    public void Limits_cap_sides_frames_and_the_pixel_budget(int width, int height, int frames, string? expected) =>
        Assert.Equal(expected, AvatarRules.CheckLimits(new AvatarImageInfo(width, height, frames)));

    [Theory]
    [InlineData(-1, 0, 10, 10)]
    [InlineData(0, -1, 10, 10)]
    [InlineData(91, 0, 10, 10)]
    [InlineData(0, 41, 10, 10)]
    [InlineData(0, 0, 0, 0)]
    public void A_crop_outside_the_image_is_refused(int x, int y, int width, int height)
    {
        var (crop, error) = AvatarRules.ResolveCrop(AvatarTargetKind.User, new AvatarImageInfo(100, 50, 1), new AvatarCrop(x, y, width, height));

        Assert.Null(crop);
        Assert.Equal(AvatarErrors.CropInvalid, error);
    }

    [Theory]
    [InlineData(AvatarTargetKind.User, 40, 40, true)]
    [InlineData(AvatarTargetKind.User, 41, 40, true)]
    [InlineData(AvatarTargetKind.User, 42, 40, false)]
    [InlineData(AvatarTargetKind.InvitationPreset, 40, 42, false)]
    [InlineData(AvatarTargetKind.Logo, 39, 40, true)]
    [InlineData(AvatarTargetKind.Logo, 38, 40, false)]
    [InlineData(AvatarTargetKind.Logo, 120, 40, true)]
    [InlineData(AvatarTargetKind.Logo, 161, 40, true)]
    [InlineData(AvatarTargetKind.Logo, 162, 40, false)]
    public void The_aspect_is_square_for_users_and_one_to_four_for_the_logo(AvatarTargetKind kind, int width, int height, bool fits)
    {
        var (crop, error) = AvatarRules.ResolveCrop(kind, new AvatarImageInfo(200, 100, 1), new AvatarCrop(0, 0, width, height));

        Assert.Equal(fits ? null : AvatarErrors.AspectInvalid, error);
        Assert.Equal(fits, crop is not null);
    }

    [Theory]
    [InlineData(AvatarTargetKind.User, 300, 200, 50, 0, 200, 200)]
    [InlineData(AvatarTargetKind.User, 200, 301, 0, 50, 200, 200)]
    [InlineData(AvatarTargetKind.Logo, 300, 100, 0, 0, 300, 100)]
    [InlineData(AvatarTargetKind.Logo, 500, 100, 50, 0, 400, 100)]
    [InlineData(AvatarTargetKind.Logo, 100, 300, 0, 100, 100, 100)]
    public void Without_a_crop_the_largest_centred_rectangle_of_the_aspect_is_taken(AvatarTargetKind kind, int width, int height,
        int x, int y, int cropWidth, int cropHeight)
    {
        var (crop, error) = AvatarRules.ResolveCrop(kind, new AvatarImageInfo(width, height, 1), null);

        Assert.Null(error);
        Assert.Equal(new AvatarCrop(x, y, cropWidth, cropHeight), crop);
    }

    [Theory]
    [InlineData(AvatarTargetKind.User, 300, 300, 512, 512)]
    [InlineData(AvatarTargetKind.Logo, 300, 100, 384, 128)]
    [InlineData(AvatarTargetKind.Logo, 99, 100, 128, 128)]
    [InlineData(AvatarTargetKind.Logo, 401, 100, 512, 128)]
    public void Output_is_512_square_or_height_128(AvatarTargetKind kind, int cropWidth, int cropHeight, int width, int height) =>
        Assert.Equal((width, height), AvatarRules.OutputSize(kind, new AvatarCrop(0, 0, cropWidth, cropHeight)));

    [Fact]
    public void File_names_carry_owner_and_version()
    {
        var owner = Guid.Parse("01938a2b-0000-7000-8000-000000000001");

        Assert.Equal("user-01938a2b-0000-7000-8000-000000000001-0a1b2c3d.webp",
            AvatarFileNames.For(new AvatarTarget(AvatarTargetKind.User, owner), "0a1b2c3d", "webp"));
        Assert.Equal("invite-01938a2b-0000-7000-8000-000000000001-0a1b2c3d.gif",
            AvatarFileNames.For(new AvatarTarget(AvatarTargetKind.InvitationPreset, owner), "0a1b2c3d", "gif"));
        Assert.Equal("logo-0a1b2c3d.png", AvatarFileNames.For(new AvatarTarget(AvatarTargetKind.Logo), "0a1b2c3d", "png"));
    }

    [Theory]
    [InlineData("logo-0a1b2c3d.webp", "0a1b2c3d")]
    [InlineData("user-01938a2b-0000-7000-8000-000000000001-ffffffff.gif", "ffffffff")]
    [InlineData("logo-0A1B2C3D.webp", null)]
    [InlineData("logo-0a1b2c3.webp", null)]
    [InlineData("logo-0a1b2c3d.svg", null)]
    [InlineData(".upload-0a1b2c3d.webp", null)]
    [InlineData("../logo-0a1b2c3d.webp", null)]
    [InlineData(null, null)]
    public void The_version_is_the_sha8_of_a_known_name(string? name, string? version) =>
        Assert.Equal(version, AvatarFileNames.Version(name));
}
