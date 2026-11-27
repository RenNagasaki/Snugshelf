using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Server.Monitoring;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Tests;

/// <summary>Admin-Dashboard (D118): Messwerte, Bandbreite lokal/entfernt, GPU über <c>nvidia-smi</c>, Endpunkt nur für Admins.</summary>
public sealed class ResourceMonitorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeProcesses : IProcessUsageProbe
    {
        public Dictionary<int, TimeSpan> Cpu { get; } = [];

        public long Memory { get; set; }

        public IReadOnlyList<int>? LastChildren { get; private set; }

        private int _reads;
        private readonly List<(int Count, TaskCompletionSource Done)> _waiters = [];

        public int Reads => Volatile.Read(ref _reads);

        public Task ReadCount(int count)
        {
            lock (_waiters)
            {
                if (_reads >= count)
                    return Task.CompletedTask;
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((count, done));
                return done.Task;
            }
        }

        public ProcessUsage Read(IReadOnlyList<int> childProcessIds)
        {
            lock (_waiters)
            {
                _reads++;
                foreach (var waiter in _waiters.Where(w => w.Count <= _reads).ToList())
                {
                    waiter.Done.TrySetResult();
                    _waiters.Remove(waiter);
                }
            }
            LastChildren = childProcessIds;
            return new ProcessUsage(new Dictionary<int, TimeSpan>(Cpu), Memory);
        }
    }

    private sealed class FakeGpu : IGpuProbe
    {
        public (GpuReading? Reading, string? Unavailable) Current { get; set; } = (null, GpuUnavailableReasons.NotConfigured);
    }

    private static (ResourceMonitor Monitor, FakeProcesses Processes, FakeGpu Gpu, TrafficCounter Traffic, FakeTimeProvider Time) Create(
        IReadOnlyList<int>? children = null)
    {
        var processes = new FakeProcesses();
        var gpu = new FakeGpu();
        var traffic = new TrafficCounter();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero));
        var monitor = new ResourceMonitor(processes, gpu, traffic, () => children ?? [], new StartupCompletion(), time);
        return (monitor, processes, gpu, traffic, time);
    }

    [Fact]
    public void First_sample_only_sets_the_baseline()
    {
        var (monitor, processes, _, _, _) = Create();
        processes.Cpu[1] = TimeSpan.FromSeconds(30);

        monitor.Sample();

        Assert.Empty(monitor.Snapshot().Samples);
    }

    [Fact]
    public void Cpu_memory_and_bandwidth_are_rates_over_the_interval()
    {
        var (monitor, processes, _, traffic, time) = Create();
        processes.Cpu[1] = TimeSpan.FromSeconds(10);
        monitor.Sample();

        // 2 s Wandzeit, 1 s CPU: bei N Kernen 50 / N Prozent.
        processes.Cpu[1] = TimeSpan.FromSeconds(11);
        processes.Memory = 512L * 1024 * 1024;
        traffic.Add(local: true, 4_000_000);
        traffic.Add(local: false, 1_000);
        time.Advance(TimeSpan.FromSeconds(2));
        monitor.Sample();

        var sample = Assert.Single(monitor.Snapshot().Samples);
        Assert.Equal(Math.Round(50.0 / ResourceMonitor.CpuCores, 1), sample.CpuPercent);
        Assert.Equal(512L * 1024 * 1024, sample.MemoryBytes);
        Assert.Equal(2_000_000, sample.SentLocalBytesPerSecond);
        Assert.Equal(500, sample.SentRemoteBytesPerSecond);
        Assert.Equal(time.GetUtcNow(), sample.At);
    }

    [Fact]
    public void Cpu_is_capped_at_100_percent()
    {
        var (monitor, processes, _, _, time) = Create();
        processes.Cpu[1] = TimeSpan.Zero;
        monitor.Sample();
        processes.Cpu[1] = TimeSpan.FromSeconds(2 * ResourceMonitor.CpuCores + 5);
        time.Advance(TimeSpan.FromSeconds(2));

        monitor.Sample();

        Assert.Equal(100, Assert.Single(monitor.Snapshot().Samples).CpuPercent);
    }

    [Fact]
    public void Child_process_ids_go_to_the_probe()
    {
        var (monitor, processes, _, _, _) = Create([41, 42]);

        monitor.Sample();

        Assert.Equal([41, 42], processes.LastChildren);
    }

    [Fact]
    public void History_keeps_the_newest_samples_up_to_capacity()
    {
        var (monitor, processes, _, _, time) = Create();
        processes.Cpu[1] = TimeSpan.Zero;
        monitor.Sample();
        var start = time.GetUtcNow();
        for (var i = 1; i <= ResourceMonitor.Capacity + 5; i++)
        {
            time.Advance(ResourceMonitor.Interval);
            monitor.Sample();
        }

        var samples = monitor.Snapshot().Samples;

        Assert.Equal(ResourceMonitor.Capacity, samples.Count);
        Assert.Equal(start + ResourceMonitor.Interval * 6, samples[0].At);
        Assert.Equal(time.GetUtcNow(), samples[^1].At);
    }

    [Fact]
    public async Task A_clock_jump_takes_one_sample_not_one_per_missed_interval()
    {
        var processes = new FakeProcesses();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero));
        var startup = new StartupCompletion();
        using var monitor = new ResourceMonitor(processes, new FakeGpu(), new TrafficCounter(), () => [], startup, time);
        await monitor.StartAsync(Ct);
        startup.MarkCompleted();
        await processes.ReadCount(1).WaitAsync(Ct);

        // Bis der Dienst seinen Timer gestellt hat, verschiebt jeder Sprung nur die Uhr.
        while (processes.Reads == 1)
        {
            time.Advance(TimeSpan.FromDays(1));
            await Task.Yield();
        }
        await processes.ReadCount(2).WaitAsync(Ct);

        Assert.Equal(2, processes.Reads);
        await monitor.StopAsync(Ct);
    }

    [Fact]
    public void Gpu_reading_and_reason_reach_the_view()
    {
        var (monitor, processes, gpu, _, time) = Create();
        processes.Cpu[1] = TimeSpan.Zero;
        gpu.Current = (new GpuReading("RTX 3060", 12, 30, 25, 512L * 1024 * 1024, 12L * 1024 * 1024 * 1024), null);
        monitor.Sample();
        time.Advance(ResourceMonitor.Interval);
        monitor.Sample();

        var view = monitor.Snapshot();
        var sample = Assert.Single(view.Samples);

        Assert.Equal(new GpuView("RTX 3060", 12L * 1024 * 1024 * 1024), view.Gpu);
        Assert.Null(view.GpuUnavailable);
        Assert.Equal((12d, 30d, 25d, 512L * 1024 * 1024), (sample.GpuPercent, sample.GpuEncoderPercent, sample.GpuDecoderPercent, sample.GpuMemoryBytes));

        gpu.Current = (null, GpuUnavailableReasons.Unavailable);
        Assert.Equal((null, "unavailable"), (monitor.Snapshot().Gpu, monitor.Snapshot().GpuUnavailable));
    }

    [Fact]
    public void Cpu_tracker_counts_new_processes_fully_and_ignores_ended_ones()
    {
        var tracker = new CpuTimeTracker();
        Assert.Null(tracker.Advance(new Dictionary<int, TimeSpan> { [1] = TimeSpan.FromSeconds(5), [7] = TimeSpan.FromSeconds(3) }));

        // 1 läuft weiter (+1 s), 7 ist beendet, 9 neu mit 2 s.
        var used = tracker.Advance(new Dictionary<int, TimeSpan> { [1] = TimeSpan.FromSeconds(6), [9] = TimeSpan.FromSeconds(2) });

        Assert.Equal(TimeSpan.FromSeconds(3), used);
    }

    [Fact]
    public void Cpu_tracker_never_counts_a_falling_time()
    {
        var tracker = new CpuTimeTracker();
        tracker.Advance(new Dictionary<int, TimeSpan> { [1] = TimeSpan.FromSeconds(5) });

        // Gleiche ID, neuer Prozess mit kleinerer Zeit.
        Assert.Equal(TimeSpan.Zero, tracker.Advance(new Dictionary<int, TimeSpan> { [1] = TimeSpan.FromSeconds(1) }));
    }

    [Theory]
    [InlineData("0, NVIDIA GeForce RTX 3060, 17, 34, 21, 1024, 12288", "NVIDIA GeForce RTX 3060", 17d, 34d, 21d, 1024L, 12288L)]
    [InlineData("0, Tesla T4, [N/A], [N/A], 5, [N/A], 15360", "Tesla T4", null, null, 5d, null, 15360L)]
    [InlineData("0, GPU, 150, -1, 0, 0, 1", "GPU", 100d, null, 0d, 0L, 1L)]
    public void Nvidia_smi_line_is_parsed(string line, string name, double? gpu, double? encoder, double? decoder, long? usedMib, long? totalMib)
    {
        var reading = NvidiaSmiGpuProbe.Parse(line);

        Assert.Equal(new GpuReading(name, gpu, encoder, decoder, usedMib * 1024 * 1024, totalMib * 1024 * 1024), reading);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1, Second GPU, 10, 10, 10, 1, 2")]
    [InlineData("0, , 10, 10, 10, 1, 2")]
    [InlineData("0, GPU, 10, 10")]
    [InlineData("Failed to initialize NVML: Driver/library version mismatch")]
    public void Nvidia_smi_lines_without_gpu_zero_are_ignored(string? line) => Assert.Null(NvidiaSmiGpuProbe.Parse(line));

    [Theory]
    [InlineData("none", "notConfigured")]
    [InlineData("vaapi", "unsupported")]
    [InlineData("qsv", "unsupported")]
    [InlineData("nvenc", "unavailable")]
    public void Gpu_probe_names_the_reason_without_reading(string hardware, string reason)
    {
        using var factory = new PublicAccessFactory(new Dictionary<string, string?> { ["Transcode:Hardware"] = hardware });
        var probe = factory.Services.GetRequiredService<NvidiaSmiGpuProbe>();

        Assert.Equal((null, reason), probe.Current);
    }

    [Fact]
    public async Task Response_bytes_are_counted_by_client_network()
    {
        using var factory = new PublicAccessFactory(new Dictionary<string, string?> { ["Http:LocalNetworks"] = "10.0.0.0/8" });
        var traffic = factory.Services.GetRequiredService<TrafficCounter>();

        var (local0, remote0) = (traffic.SentLocal, traffic.SentRemote);
        var lanBytes = await BodyLengthAsync(factory, "10.1.2.3");
        Assert.Equal((local0 + lanBytes, remote0), (traffic.SentLocal, traffic.SentRemote));

        var internetBytes = await BodyLengthAsync(factory, "203.0.113.9");
        Assert.Equal((local0 + lanBytes, remote0 + internetBytes), (traffic.SentLocal, traffic.SentRemote));
    }

    private static async Task<long> BodyLengthAsync(PublicAccessFactory factory, string remote)
    {
        using var client = factory.CreateClientFrom(remote);
        var body = await client.GetByteArrayAsync("/api/v1/system/info", Ct);
        Assert.NotEmpty(body);
        return body.Length;
    }

    [Fact]
    public async Task Static_files_count_their_full_length()
    {
        var webRoot = Path.Combine(Path.GetTempPath(), "snugshelf-tests", "wwwroot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(webRoot, "assets"));
        try
        {
            File.WriteAllText(Path.Combine(webRoot, "index.html"), "<html><head></head><body></body></html>");
            var content = new byte[150_000];
            new Random(7).NextBytes(content);
            File.WriteAllBytes(Path.Combine(webRoot, "assets", "big-A1b2C3d4.bin"), content);
            using var factory = new PublicAccessFactory(webRoot: webRoot);
            var traffic = factory.Services.GetRequiredService<TrafficCounter>();
            using var client = factory.CreateClientFrom("127.0.0.1");
            var before = traffic.SentLocal;

            var body = await client.GetByteArrayAsync("/assets/big-A1b2C3d4.bin", Ct);

            Assert.Equal(content, body);
            Assert.Equal(before + content.Length, traffic.SentLocal);
        }
        finally
        {
            Directory.Delete(webRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Resources_are_admin_only()
    {
        using var factory = new PublicAccessFactory();
        using var client = factory.CreateClient();

        using var anonymous = await client.GetAsync("/api/v1/system/resources", Ct);
        using var userRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/system/resources");
        userRequest.Headers.Authorization = TestAuth.User(Guid.NewGuid());
        using var user = await client.SendAsync(userRequest, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, user.StatusCode);
    }

    [Fact]
    public async Task Admin_gets_limits_and_the_reason_for_missing_gpu()
    {
        using var factory = new PublicAccessFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/system/resources");
        request.Headers.Authorization = TestAuth.Admin(Guid.NewGuid());

        using var response = await client.SendAsync(request, Ct);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var root = doc.RootElement;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, root.GetProperty("intervalSeconds").GetInt32());
        Assert.Equal(Environment.ProcessorCount, root.GetProperty("cpuCores").GetInt32());
        Assert.Equal(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, root.GetProperty("memoryLimitBytes").GetInt64());
        Assert.Equal("notConfigured", root.GetProperty("gpuUnavailable").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("gpu").ValueKind);
        Assert.Equal(JsonValueKind.Array, root.GetProperty("samples").ValueKind);
    }
}
