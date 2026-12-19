using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Core.Data;
using Snugshelf.Server.Database;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Tests;

public sealed class DatabaseHostTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "snugshelf-dbhost-" + Guid.NewGuid().ToString("N"));

    public DatabaseHostTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Provider_lock_file_is_missing_then_holds_the_provider()
    {
        var file = new ProviderLockFile(_dir);

        Assert.Null(file.Read());
        file.Write(DatabaseKind.Sqlite);

        Assert.Equal("sqlite", file.Read());
        Assert.Equal(Path.Combine(_dir, "database.lock"), file.Path);
        Assert.DoesNotContain(Directory.EnumerateFiles(_dir), f => f.EndsWith(".tmp", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(InstanceLockState.Held, true, false)]
    [InlineData(InstanceLockState.Reacquired, true, false)]
    [InlineData(InstanceLockState.Lost, false, true)]
    public async Task Monitor_shuts_down_with_exit_code_only_when_the_lock_is_lost(InstanceLockState state, bool readyAfter, bool stopped)
    {
        var (monitor, readiness, lifetime, exitCode) = Monitor(new FakeLock(state));

        Assert.Equal(state, await monitor.CheckOnceAsync(Ct));

        Assert.Equal(readyAfter, readiness.IsReady);
        Assert.Equal(stopped, lifetime.Stopped);
        Assert.Equal(stopped ? ExitCodes.InstanceLocked : ExitCodes.Ok, exitCode.Code);
    }

    [Fact]
    public async Task Monitor_counts_a_failing_check_as_lost()
    {
        var (monitor, _, lifetime, exitCode) = Monitor(new FakeLock(null));

        Assert.Equal(InstanceLockState.Lost, await monitor.CheckOnceAsync(Ct));
        Assert.True(lifetime.Stopped);
        Assert.Equal(ExitCodes.InstanceLocked, exitCode.Code);
    }

    [Fact]
    public async Task Monitor_does_nothing_without_a_held_lock()
    {
        var readiness = new Readiness();
        readiness.MarkReady();
        var lifetime = new FakeLifetime();
        var monitor = new InstanceLockMonitor(new InstanceLockHolder(), readiness, lifetime, new ProcessExitCode(), NullLogger<InstanceLockMonitor>.Instance);

        Assert.Null(await monitor.CheckOnceAsync(Ct));
        Assert.False(lifetime.Stopped);
    }

    private static (InstanceLockMonitor, Readiness, FakeLifetime, ProcessExitCode) Monitor(IInstanceLock instanceLock)
    {
        var holder = new InstanceLockHolder();
        holder.Set(instanceLock);
        var readiness = new Readiness();
        readiness.MarkReady();
        var lifetime = new FakeLifetime();
        var exitCode = new ProcessExitCode();
        return (new InstanceLockMonitor(holder, readiness, lifetime, exitCode, NullLogger<InstanceLockMonitor>.Instance), readiness, lifetime, exitCode);
    }

    /// <summary><paramref name="state"/> = null wirft bei der Prüfung.</summary>
    private sealed class FakeLock(InstanceLockState? state) : IInstanceLock
    {
        public Task<bool> TryAcquireAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<InstanceLockState> CheckAsync(CancellationToken cancellationToken) =>
            state is { } s ? Task.FromResult(s) : throw new IOException("connection reset");

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeLifetime : IHostApplicationLifetime
    {
        public bool Stopped { get; private set; }

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() => Stopped = true;
    }
}
