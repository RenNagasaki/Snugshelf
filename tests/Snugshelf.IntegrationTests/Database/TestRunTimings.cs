using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Snugshelf.IntegrationTests.Database;

/// <summary>
/// Opt-in timing records of the integration test harness (plan 2026-12-02-pg18-diagnosis, "Record formats"): with
/// <c>SNUGSHELF_TEST_TIMINGS_DIR</c> set, each test process appends to <c>timings-&lt;pid&gt;.tsv</c> in that directory.
/// </summary>
internal static class TestRunTimings
{
    public const string DirectoryVariable = "SNUGSHELF_TEST_TIMINGS_DIR";

    public const string Header =
        "utc\tevent\ttest\tkind\tms\tbuild_ms\tstartup_ms\tstart_ms\tlive_hosts\tthreads\theap_mb\tpool_threads\tpool_pending\tgc_gen2\tgc_pause_ms";

    private static readonly Lock Gate = new();
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static volatile string? _directory = Normalize(Environment.GetEnvironmentVariable(DirectoryVariable));
    private static int _liveHosts;

    public static string? Directory => _directory;

    public static int LiveHosts => Volatile.Read(ref _liveHosts);

    public static string FilePath(string directory) => Path.Combine(directory, $"timings-{Environment.ProcessId}.tsv");

    /// <summary>Sets the output directory (null or blank = off, as with the variable unset) and returns the previous one.</summary>
    public static string? Redirect(string? directory)
    {
        lock (Gate)
        {
            var previous = _directory;
            _directory = Normalize(directory);
            return previous;
        }
    }

    public static void HostBuilt() => Interlocked.Increment(ref _liveHosts);

    public static void HostStarted(DateTime utc, string? kind, long startTimestamp, long? builtTimestamp, long? startupDoneTimestamp, long? startedTimestamp)
    {
        var live = LiveHosts;
        if (_directory is null)
            return;
        var end = startedTimestamp ?? startupDoneTimestamp ?? builtTimestamp ?? Stopwatch.GetTimestamp();
        Append(utc, "host-start", kind, Ms(startTimestamp, end),
            builtTimestamp is { } built ? Ms(startTimestamp, built) : null,
            startupDoneTimestamp is { } startupDone && builtTimestamp is { } beforeStartup ? Ms(beforeStartup, startupDone) : null,
            startedTimestamp is { } started && startupDoneTimestamp is { } beforeStart ? Ms(beforeStart, started) : null,
            live);
    }

    public static void HostStopped(DateTime utc, string? kind, long startTimestamp)
    {
        var live = Interlocked.Decrement(ref _liveHosts);
        if (_directory is null)
            return;
        Append(utc, "host-stop", kind, Ms(startTimestamp, Stopwatch.GetTimestamp()), null, null, null, live);
    }

    public static void DatabaseCreated(DateTime utc, string kind, long startTimestamp) => Record(utc, "db-create", kind, startTimestamp);

    public static void TemplateCreated(DateTime utc, string kind, long startTimestamp) => Record(utc, "template-create", kind, startTimestamp);

    private static void Record(DateTime utc, string evt, string kind, long startTimestamp)
    {
        if (_directory is null)
            return;
        Append(utc, evt, kind, Ms(startTimestamp, Stopwatch.GetTimestamp()), null, null, null, LiveHosts);
    }

    private static string? Normalize(string? directory) => string.IsNullOrWhiteSpace(directory) ? null : directory;

    private static long Ms(long from, long to) => (long)Stopwatch.GetElapsedTime(from, to).TotalMilliseconds;

    private static void Append(DateTime utc, string evt, string? kind, long ms, long? buildMs, long? startupMs, long? startMs, int liveHosts)
    {
        var inv = CultureInfo.InvariantCulture;
        using var process = Process.GetCurrentProcess();
        var test = TestContext.Current.Test?.TestDisplayName;
        var line = new StringBuilder()
            .Append(utc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", inv)).Append('\t')
            .Append(evt).Append('\t')
            .Append(test is null ? "" : test.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ')).Append('\t')
            .Append(kind).Append('\t')
            .Append(ms.ToString(inv)).Append('\t')
            .Append(buildMs?.ToString(inv)).Append('\t')
            .Append(startupMs?.ToString(inv)).Append('\t')
            .Append(startMs?.ToString(inv)).Append('\t')
            .Append(liveHosts.ToString(inv)).Append('\t')
            .Append(process.Threads.Count.ToString(inv)).Append('\t')
            .Append((GC.GetTotalMemory(false) / (1024d * 1024d)).ToString("0.0", inv)).Append('\t')
            .Append(ThreadPool.ThreadCount.ToString(inv)).Append('\t')
            .Append(ThreadPool.PendingWorkItemCount.ToString(inv)).Append('\t')
            .Append(GC.CollectionCount(2).ToString(inv)).Append('\t')
            .Append(((long)GC.GetTotalPauseDuration().TotalMilliseconds).ToString(inv))
            .Append('\n')
            .ToString();

        lock (Gate)
        {
            var directory = _directory;
            if (directory is null)
                return;
            System.IO.Directory.CreateDirectory(directory);
            var path = FilePath(directory);
            // One append per line opens and closes the file, so a killed job keeps every line written so far.
            File.AppendAllText(path, File.Exists(path) ? line : Header + "\n" + line, Utf8NoBom);
        }
    }
}
