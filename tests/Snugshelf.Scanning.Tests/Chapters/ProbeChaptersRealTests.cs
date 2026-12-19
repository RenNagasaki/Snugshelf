using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Scanning.Probing;

namespace Snugshelf.Scanning.Tests.Chapters;

public class ProbeChaptersRealTests
{
    /// <summary>
    /// Fixture made once from an ffmetadata file with three 1/1000 chapters (0-2000 "Opening", 2000-4000 untitled,
    /// 4000-6000 "Credits") by <c>ffmpeg -f lavfi -i testsrc2=size=64x36:rate=5 -i chapters.txt -t 6 -map 0:v
    /// -map_metadata:g -1 -map_chapters 1 -fflags +bitexact -c:v libx264 -preset ultrafast probe-chapters.mkv</c>.
    /// </summary>
    [Fact]
    public async Task Real_ffprobe_reads_the_chapters_of_the_fixture()
    {
        if (FfprobeMediaProbe.Locate() is null)
            Assert.Skip("ffprobe is not installed.");
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "probe-chapters.mkv");

        var attempt = await new FfprobeMediaProbe(NullLogger<FfprobeMediaProbe>.Instance).TryProbeAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(ProbeStatus.Ok, attempt.Status);
        Assert.Equal(
            [
                new ProbedChapter(0, 0, 20_000_000, "Opening"),
                new ProbedChapter(1, 20_000_000, 40_000_000, null),
                new ProbedChapter(2, 40_000_000, 60_000_000, "Credits"),
            ],
            attempt.Result!.Chapters);
    }
}
