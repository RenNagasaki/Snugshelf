using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Scanning.Probing;

namespace Snugshelf.Scanning.Tests.Chapters;

/// <summary>Probe arguments, stdout cap and the failure kinds of <see cref="IMediaProbe.TryProbeAsync"/>.</summary>
public class ProbeStatusTests
{
    private static readonly ProbeResult Sample = new("mkv", null, null, null, null, null, []);

    private static string Fixture => Path.Combine(AppContext.BaseDirectory, "fixtures", "probe-chapters.mkv");

    [Fact]
    public void Arguments_request_format_streams_and_chapters_in_one_call()
    {
        Assert.Equal(
            ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", "-show_chapters", "--", "/m/a.mkv"],
            FfprobeMediaProbe.Arguments("/m/a.mkv"));
    }

    [Theory]
    [InlineData(9, null)]
    [InlineData(10, "0123456789")]
    [InlineData(11, "0123456789")]
    public async Task Read_capped_returns_null_only_above_the_cap(int cap, string? expected)
    {
        Assert.Equal(expected, await FfprobeMediaProbe.ReadCappedAsync(new StringReader("0123456789"), cap, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Read_capped_of_an_empty_reader_is_empty_text()
    {
        Assert.Equal("", await FfprobeMediaProbe.ReadCappedAsync(new StringReader(""), 0, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Default_try_probe_maps_null_to_unreadable_and_a_result_to_ok()
    {
        IMediaProbe failing = new FixedProbe(null);
        IMediaProbe working = new FixedProbe(Sample);

        Assert.Equal(new ProbeAttempt(ProbeStatus.Unreadable, null), await failing.TryProbeAsync("/m/a.mkv", TestContext.Current.CancellationToken));
        Assert.Equal(new ProbeAttempt(ProbeStatus.Ok, Sample), await working.TryProbeAsync("/m/a.mkv", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Missing_ffprobe_is_unavailable_and_logged_once()
    {
        var logger = new CountingLogger();
        var probe = new FfprobeMediaProbe(logger, () => null, TimeSpan.FromSeconds(10), 1024);
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(new ProbeAttempt(ProbeStatus.Unavailable, null), await probe.TryProbeAsync("/m/a.mkv", ct));
        Assert.Equal(new ProbeAttempt(ProbeStatus.Unavailable, null), await probe.TryProbeAsync("/m/b.mkv", ct));
        Assert.Null(await probe.ProbeAsync("/m/c.mkv", ct));
        Assert.Equal(1, logger.Warnings);
    }

    [Fact]
    public async Task Ffprobe_that_cannot_be_started_is_unavailable_and_logged_once()
    {
        if (OperatingSystem.IsWindows())
            Assert.Skip("Execute permission is a Unix concept.");
        var executable = Path.Combine(Path.GetTempPath(), "snugshelf-ffprobe-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(executable, "not a program", TestContext.Current.CancellationToken);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        try
        {
            var logger = new CountingLogger();
            var probe = new FfprobeMediaProbe(logger, () => executable, TimeSpan.FromSeconds(10), 1024);

            Assert.Equal(ProbeStatus.Unavailable, (await probe.TryProbeAsync("/m/a.mkv", TestContext.Current.CancellationToken)).Status);
            Assert.Equal(ProbeStatus.Unavailable, (await probe.TryProbeAsync("/m/b.mkv", TestContext.Current.CancellationToken)).Status);
            Assert.Equal(1, logger.Warnings);
        }
        finally
        {
            File.Delete(executable);
        }
    }

    [Fact]
    public async Task Non_media_file_is_unreadable()
    {
        if (FfprobeMediaProbe.Locate() is null)
            Assert.Skip("ffprobe is not installed.");
        var path = Path.Combine(Path.GetTempPath(), "snugshelf-probe-" + Guid.NewGuid().ToString("N") + ".mkv");
        await File.WriteAllTextAsync(path, "not a video", TestContext.Current.CancellationToken);
        try
        {
            var attempt = await new FfprobeMediaProbe(NullLogger<FfprobeMediaProbe>.Instance).TryProbeAsync(path, TestContext.Current.CancellationToken);

            Assert.Equal(new ProbeAttempt(ProbeStatus.Unreadable, null), attempt);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Output_above_the_cap_is_unreadable_not_timed_out()
    {
        var ffprobe = FfprobeMediaProbe.Locate();
        if (ffprobe is null)
            Assert.Skip("ffprobe is not installed.");
        var logger = new CountingLogger();
        var probe = new FfprobeMediaProbe(logger, () => ffprobe, TimeSpan.FromSeconds(10), 64);

        var attempt = await probe.TryProbeAsync(Fixture, TestContext.Current.CancellationToken);

        Assert.Equal(new ProbeAttempt(ProbeStatus.Unreadable, null), attempt);
        Assert.Equal(1, logger.Warnings);
    }

    [Fact]
    public async Task Caller_cancellation_throws()
    {
        var ffprobe = FfprobeMediaProbe.Locate();
        if (ffprobe is null)
            Assert.Skip("ffprobe is not installed.");
        var probe = new FfprobeMediaProbe(NullLogger<FfprobeMediaProbe>.Instance, () => ffprobe, TimeSpan.FromSeconds(10), 1024 * 1024);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe.TryProbeAsync(Fixture, cancelled.Token));
    }

    private sealed class FixedProbe(ProbeResult? result) : IMediaProbe
    {
        public Task<ProbeResult?> ProbeAsync(string path, CancellationToken cancellationToken) => Task.FromResult(result);
    }

    private sealed class CountingLogger : ILogger<FfprobeMediaProbe>
    {
        private int _warnings;

        public int Warnings => _warnings;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
                Interlocked.Increment(ref _warnings);
        }
    }
}
