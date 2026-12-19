using Snugshelf.Core.Avatars;
using Snugshelf.Server.Avatars;

namespace Snugshelf.Server.Tests.Avatars;

/// <summary>FFmpeg capability parsing, ffprobe output and the processing command for avatars (D155), without running FFmpeg.</summary>
public sealed class AvatarFfmpegTests
{
    private const string JellyfinEncoders = """
        Encoders:
         V..... = Video
         ------
         V....D apng                 APNG (Animated Portable Network Graphics) image
         V....D gif                  GIF (Graphics Interchange Format)
         VF...D png                  PNG (Portable Network Graphics) image
         V....D libwebp_anim         libwebp WebP image (codec webp)
         V....D libwebp              libwebp WebP image (codec webp)
        """;

    private const string NoWebpEncoders = """
         V....D gif                  GIF (Graphics Interchange Format)
         VF...D png                  PNG (Portable Network Graphics) image
        """;

    [Fact]
    public void Capabilities_come_from_the_name_column()
    {
        Assert.Equal(new AvatarCodecs(true, true), AvatarCodecs.Parse(JellyfinEncoders));
        Assert.Equal(new AvatarCodecs(false, false), AvatarCodecs.Parse(NoWebpEncoders));
    }

    [Theory]
    [InlineData(AvatarImageType.Gif, "gif")]
    [InlineData(AvatarImageType.Png, "png_pipe")]
    [InlineData(AvatarImageType.Jpeg, "jpeg_pipe")]
    public void The_demuxer_is_forced_per_type(AvatarImageType type, string demuxer) =>
        Assert.Equal(demuxer, AvatarFfmpeg.Demuxer(type));

    [Fact]
    public void Probe_reads_size_and_frames_and_swaps_sides_for_a_quarter_turn()
    {
        Assert.Equal(new AvatarImageInfo(40, 30, 4),
            AvatarFfmpeg.ParseProbe("""{"streams":[{"width":40,"height":30,"nb_read_packets":"4"}]}"""));
        Assert.Equal(new AvatarImageInfo(30, 40, 1),
            AvatarFfmpeg.ParseProbe("""{"streams":[{"width":40,"height":30,"nb_read_packets":"1","side_data_list":[{"rotation":-90}]}]}"""));
        Assert.Equal(new AvatarImageInfo(40, 30, 1),
            AvatarFfmpeg.ParseProbe("""{"streams":[{"width":40,"height":30,"nb_read_packets":"1","side_data_list":[{"rotation":180}]}]}"""));
    }

    [Theory]
    [InlineData("""{"streams":[]}""")]
    [InlineData("""{"streams":[{"width":40,"height":30}]}""")]
    [InlineData("""{"programs":[]}""")]
    [InlineData("not json")]
    public void Probe_without_a_video_stream_is_unreadable(string json) => Assert.Null(AvatarFfmpeg.ParseProbe(json));

    [Fact]
    public void Probe_allows_only_the_file_protocol_and_forces_the_demuxer()
    {
        var args = AvatarFfmpeg.ProbeArguments("gif", "/config/avatars/.upload-1");

        Assert.Equal(["-protocol_whitelist", "file", "-f", "gif"], args.Skip(2).Take(4));
        Assert.Equal("file:/config/avatars/.upload-1", args[^1]);
    }

    [Fact]
    public void Animation_becomes_animated_webp_when_the_encoder_exists()
    {
        var command = AvatarFfmpeg.Process("gif", "/a/in", "/a/out", AvatarTargetKind.User, new AvatarCrop(5, 0, 30, 30), animated: true,
            new AvatarCodecs(true, true));

        Assert.Equal(("/a/out.webp", "webp"), (command.Output, command.Extension));
        Assert.Contains("crop=30:30:5:0,scale=512:512:flags=lanczos", command.Arguments);
        Assert.Equal(["-c:v", "libwebp_anim"], ArgumentsAfter(command, "-c:v", 2));
        Assert.Equal(["-protocol_whitelist", "file", "-f", "gif", "-i", "file:/a/in"], ArgumentsAfter(command, "-protocol_whitelist", 6));
        Assert.Equal("file:/a/out.webp", command.Arguments[^1]);
    }

    [Fact]
    public void Animation_without_the_encoder_becomes_a_gif_with_its_own_palette()
    {
        var command = AvatarFfmpeg.Process("gif", "/a/in", "/a/out", AvatarTargetKind.Logo, new AvatarCrop(0, 0, 300, 100), animated: true,
            new AvatarCodecs(false, true));

        Assert.Equal("gif", command.Extension);
        Assert.Equal(["-map", "[out]"], ArgumentsAfter(command, "-map", 2));
        Assert.Contains("[0:v:0]crop=300:100:0:0,scale=384:128:flags=lanczos,split[a][b];[a]palettegen=reserve_transparent=1[p];[b][p]paletteuse[out]",
            command.Arguments);
    }

    [Theory]
    [InlineData(true, "webp", "libwebp")]
    [InlineData(false, "png", "png")]
    public void A_still_image_becomes_one_webp_or_png_frame(bool staticWebp, string extension, string codec)
    {
        var command = AvatarFfmpeg.Process("png_pipe", "/a/in", "/a/out", AvatarTargetKind.User, new AvatarCrop(0, 0, 10, 10), animated: false,
            new AvatarCodecs(true, staticWebp));

        Assert.Equal(extension, command.Extension);
        Assert.Equal(["-frames:v", "1", "-c:v", codec], ArgumentsAfter(command, "-frames:v", 4));
    }

    private static string[] ArgumentsAfter(AvatarCommand command, string first, int count)
    {
        var index = command.Arguments.ToList().IndexOf(first);
        Assert.True(index >= 0, $"{first} missing");
        return [.. command.Arguments.Skip(index).Take(count)];
    }
}
