using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using Snugshelf.Streaming.Ffmpeg;

namespace Snugshelf.IntegrationTests.Avatars;

/// <summary>
/// Size and frame count of a processed avatar: ffprobe for GIF, PNG and still WebP; an animated WebP from its RIFF
/// chunks (canvas of <c>VP8X</c>, one <c>ANMF</c> per frame), because not every FFmpeg build can demux it.
/// </summary>
internal static class ImageFacts
{
    public static async Task<(int Width, int Height, int Frames)> ReadAsync(byte[] bytes, string extension, CancellationToken cancellationToken)
    {
        if (extension == "webp" && Animated(bytes) is { } animated)
            return animated;
        var path = Path.Combine(Path.GetTempPath(), $"snugshelf-avatar-{Guid.NewGuid():N}.{extension}");
        await File.WriteAllBytesAsync(path, bytes, cancellationToken);
        try
        {
            var demuxer = extension switch { "gif" => "gif", "png" => "png_pipe", _ => "webp_pipe" };
            var result = await FfmpegTools.RunAsync(FfmpegTools.Ffprobe!,
                ["-v", "error", "-f", demuxer, "-select_streams", "v:0", "-count_packets", "-show_entries", "stream=width,height,nb_read_packets",
                    "-of", "json", path], TimeSpan.FromSeconds(30), cancellationToken);
            Assert.True(result.ExitCode == 0, result.Errors);
            var stream = JsonDocument.Parse(result.Output).RootElement.GetProperty("streams")[0];
            return (stream.GetProperty("width").GetInt32(), stream.GetProperty("height").GetInt32(),
                int.Parse(stream.GetProperty("nb_read_packets").GetString()!, CultureInfo.InvariantCulture));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static (int, int, int)? Animated(byte[] bytes)
    {
        int? width = null, height = null;
        var frames = 0;
        for (var offset = 12; offset + 8 <= bytes.Length;)
        {
            var fourCc = System.Text.Encoding.ASCII.GetString(bytes, offset, 4);
            var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4));
            if (fourCc == "VP8X" && size >= 10)
            {
                width = 1 + Read24(bytes, offset + 8 + 4);
                height = 1 + Read24(bytes, offset + 8 + 7);
            }
            else if (fourCc == "ANMF")
            {
                frames++;
            }
            offset += 8 + size + (size & 1);
        }
        return frames > 0 && width is { } w && height is { } h ? (w, h, frames) : null;
    }

    private static int Read24(byte[] bytes, int offset) => bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16);
}
