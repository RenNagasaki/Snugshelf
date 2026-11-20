using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Tests;

public sealed class StartupStepTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "snugshelf-startup-" + Guid.NewGuid().ToString("N"));

    public StartupStepTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
        {
            foreach (var d in Directory.EnumerateDirectories(_dir, "*", SearchOption.AllDirectories))
                File.SetUnixFileMode(d, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Writable_folders_pass_and_missing_ones_are_created()
    {
        var missing = Path.Combine(_dir, "new", "cache");

        var errors = FolderAccessCheck.Check([("Paths:Config", _dir), ("Paths:Cache", missing)], (1000, 1000));

        Assert.Empty(errors);
        Assert.True(Directory.Exists(missing));
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(_dir), f => Path.GetFileName(f).StartsWith(".snugshelf", StringComparison.Ordinal));
    }

    /// <summary>Fertig-Kriterium T5: Abbruch mit <c>chown</c>-Hinweis. Ein Ordner unter einer Datei scheitert auch für root.</summary>
    [Fact]
    public void Unwritable_folder_names_uid_gid_and_chown()
    {
        var file = Path.Combine(_dir, "file");
        File.WriteAllText(file, "x");

        var error = Assert.Single(FolderAccessCheck.Check([("Paths:Transcode", Path.Combine(file, "transcode"))], (1000, 1001)));

        Assert.StartsWith("Paths:Transcode:", error, StringComparison.Ordinal);
        Assert.Contains("UID 1000, GID 1001", error, StringComparison.Ordinal);
        Assert.Contains("chown -R 1000:1001", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_only_folder_is_rejected()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix-Dateirechte");
            return;
        }
        if (UnixIdentity.Current() is { Uid: 0 })
            Assert.Skip("root darf trotz Dateirechten schreiben (CI-Container)");

        var readOnly = Path.Combine(_dir, "ro");
        Directory.CreateDirectory(readOnly);
        File.SetUnixFileMode(readOnly, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        var error = Assert.Single(FolderAccessCheck.Check([("Paths:Config", readOnly)], null));

        Assert.Contains("not writable", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Proc_status_yields_effective_ids()
    {
        var status = Path.Combine(_dir, "status");
        File.WriteAllLines(status, ["Name:\tdotnet", "Uid:\t1000\t1001\t1000\t1000", "Gid:\t2000\t2001\t2000\t2000"]);

        Assert.Equal((1001u, 2001u), UnixIdentity.FromProcStatus(status));
        Assert.Null(UnixIdentity.FromProcStatus(Path.Combine(_dir, "missing")));
    }

    [Fact]
    public void Transcode_cleanup_removes_only_session_folders()
    {
        var session = Path.Combine(_dir, Guid.CreateVersion7().ToString());
        Directory.CreateDirectory(Path.Combine(session, "sub"));
        File.WriteAllText(Path.Combine(session, "seg_1.m4s"), "x");
        var foreign = Path.Combine(_dir, "my-movies");
        Directory.CreateDirectory(foreign);
        var looseFile = Path.Combine(_dir, Guid.NewGuid().ToString());
        File.WriteAllText(looseFile, "x");

        var removed = TranscodeCleanup.Run(_dir, NullLogger.Instance);

        Assert.Equal(1, removed);
        Assert.False(Directory.Exists(session));
        Assert.True(Directory.Exists(foreign));
        Assert.True(File.Exists(looseFile));
    }

    [Fact]
    public void Transcode_cleanup_ignores_a_missing_folder() =>
        Assert.Equal(0, TranscodeCleanup.Run(Path.Combine(_dir, "nope"), NullLogger.Instance));

    [Fact]
    public async Task Shutdown_marks_not_ready_then_runs_steps_in_order_despite_failures()
    {
        var readiness = new Readiness();
        var calls = new List<string>();
        var steps = new IShutdownStep[]
        {
            new Step(40, "jobs", calls, readiness),
            new Step(20, "progress", calls, readiness, fail: true),
            new Step(30, "ffmpeg", calls, readiness),
        };
        var coordinator = new ShutdownCoordinator(readiness, steps, NullLogger<ShutdownCoordinator>.Instance);
        var ct = TestContext.Current.CancellationToken;

        await coordinator.StartedAsync(ct);
        Assert.True(readiness.IsReady);
        await coordinator.StoppingAsync(ct);

        Assert.False(readiness.IsReady);
        Assert.Equal(["progress:notready", "ffmpeg:notready", "jobs:notready"], calls);
    }

    private sealed class Step(int order, string name, List<string> calls, IReadiness readiness, bool fail = false) : IShutdownStep
    {
        public int Order => order;

        public string Name => name;

        public Task RunAsync(CancellationToken cancellationToken)
        {
            calls.Add($"{name}:{(readiness.IsReady ? "ready" : "notready")}");
            return fail ? throw new InvalidOperationException("boom") : Task.CompletedTask;
        }
    }

    private sealed class ModuleStep(int slot, string name, List<string> log) : IStartupStep
    {
        public int Slot => slot;

        public string Name => name;

        public Task RunAsync(CancellationToken cancellationToken)
        {
            log.Add($"{slot}:{name}");
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Module_steps_run_by_slot_then_name()
    {
        var log = new List<string>();
        IStartupStep[] steps = [new ModuleStep(StartupSlots.CleanupRuns, "a", log), new ModuleStep(StartupSlots.Sessions, "b", log), new ModuleStep(StartupSlots.Sessions, "a", log)];

        await StartupSequence.RunModuleStepsAsync(steps, NullLogger.Instance, TestContext.Current.CancellationToken);

        Assert.Equal(["11:a", "11:b", "12:a"], log);
    }

    [Fact]
    public async Task A_step_outside_the_reserved_slots_stops_the_start_before_any_step_runs()
    {
        var log = new List<string>();
        IStartupStep[] steps = [new ModuleStep(StartupSlots.Sessions, "ok", log), new ModuleStep(13, "setup", log)];

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            StartupSequence.RunModuleStepsAsync(steps, NullLogger.Instance, TestContext.Current.CancellationToken));
        Assert.Empty(log);
    }
}
