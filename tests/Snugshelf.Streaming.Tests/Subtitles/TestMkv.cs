using System.Globalization;
using Snugshelf.Streaming.Ffmpeg;

namespace Snugshelf.Streaming.Tests.Subtitles;

/// <summary>An attachment of <see cref="TestMkv.CreateAsync"/>: bytes, <c>filename</c> and <c>mimetype</c> tags.</summary>
public sealed record TestAttachment(byte[] Bytes, string FileName, string MimeType);

/// <summary>
/// A one-second MKV (black H.264, stream 0) with an optional subtitle track (stream 1, muxed from a file with the given
/// extension and text) and attachments, built by the installed ffmpeg. Skips the test without ffmpeg.
/// </summary>
public static class TestMkv
{
    public static async Task<string> CreateAsync(string folder, string? subtitle, string subtitleExtension, IReadOnlyList<TestAttachment> attachments,
        CancellationToken cancellationToken)
    {
        if (FfmpegTools.Ffmpeg is not { } ffmpeg)
        {
            Assert.Skip("ffmpeg not found");
            throw new InvalidOperationException("unreachable");
        }
        Directory.CreateDirectory(folder);
        var name = Guid.NewGuid().ToString("N");
        var path = Path.Combine(folder, name + ".mkv");
        List<string> args = ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-threads", "2",
            "-f", "lavfi", "-i", "color=c=black:size=64x36:rate=4:duration=1"];
        string? subtitleFile = null;
        if (subtitle is not null)
        {
            subtitleFile = Path.Combine(folder, name + "-in" + subtitleExtension);
            await File.WriteAllTextAsync(subtitleFile, subtitle, cancellationToken);
            args.AddRange(["-i", subtitleFile]);
        }
        args.AddRange(["-map", "0:v"]);
        if (subtitleFile is not null)
            args.AddRange(["-map", "1:s", "-c:s", "copy"]);
        args.AddRange(["-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p"]);
        var inputs = new List<string>();
        for (var i = 0; i < attachments.Count; i++)
        {
            var file = Path.Combine(folder, $"{name}-att{i.ToString(CultureInfo.InvariantCulture)}.bin");
            await File.WriteAllBytesAsync(file, attachments[i].Bytes, cancellationToken);
            inputs.Add(file);
            var tag = $"-metadata:s:t:{i.ToString(CultureInfo.InvariantCulture)}";
            args.AddRange(["-attach", file, tag, $"mimetype={attachments[i].MimeType}", tag, $"filename={attachments[i].FileName}"]);
        }
        args.Add(path);
        var result = await FfmpegTools.RunAsync(ffmpeg, args, TimeSpan.FromMinutes(1), cancellationToken);
        if (subtitleFile is not null)
            File.Delete(subtitleFile);
        foreach (var input in inputs)
            File.Delete(input);
        Assert.True(result.ExitCode == 0, $"ffmpeg failed: {result.Errors}");
        return path;
    }
}
