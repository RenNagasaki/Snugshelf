using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.Streaming.Tests.Transcoding;

/// <summary>Stichprobe gegen die Cues (Fragment n = Keyframe n, D86): nur vollständige Cues werden genommen.</summary>
public sealed class MatroskaCuesTests
{
    private static readonly double[] Cues = [0, 2, 4, 6, 8, 10, 12, 14, 50, 52, 54, 56];

    [Fact]
    public void Matching_windows_accept_the_cues()
    {
        Assert.True(CuesCheck.Matches(Cues, [0, 2, 4, 6, 8, 10]));
        Assert.True(CuesCheck.Matches(Cues, [50.0005, 52, 54]));
    }

    [Fact]
    public void A_keyframe_without_cue_or_a_cue_without_keyframe_rejects_them()
    {
        // Cues nur je Cluster: ffprobe findet Keyframes dazwischen.
        Assert.False(CuesCheck.Matches(Cues, [0, 1, 2, 3, 4]));
        // Ein Cue, der kein Keyframe ist.
        Assert.False(CuesCheck.Matches([0, 1, 2, 4], [0, 2, 4]));
        Assert.False(CuesCheck.Matches(Cues, []));
    }

    [Fact]
    public async Task Garbage_and_truncated_input_give_null()
    {
        using var empty = new MemoryStream([]);
        Assert.Null(await ReadOrNullAsync(empty));
        using var noise = new MemoryStream([0x1A, 0x45, 0xDF, 0xA3, 0x84, 1, 2]);
        Assert.Null(await ReadOrNullAsync(noise));
    }

    private static async Task<IReadOnlyList<double>?> ReadOrNullAsync(Stream stream)
    {
        var path = Path.Combine(Path.GetTempPath(), $"snugshelf-cues-{Guid.NewGuid():N}.mkv");
        await using (var file = File.Create(path))
            await stream.CopyToAsync(file, TestContext.Current.CancellationToken);
        try
        {
            return await MatroskaCues.ReadAsync(path, 0, TestContext.Current.CancellationToken);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
