using Snugshelf.Core.Data;
using Snugshelf.Data.Sqlite;

namespace Snugshelf.Data.Sqlite.Tests;

public sealed class SqliteLocalTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "snugshelf-sqlite-" + Guid.NewGuid().ToString("N"));

    public SqliteLocalTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Mounts(params string[] lines)
    {
        var path = Path.Combine(_dir, "mounts");
        File.WriteAllLines(path, lines);
        return path;
    }

    [Theory]
    [InlineData("/config/data/snugshelf.db", "nfs4")]
    [InlineData("/config/data/sub/x.db", "nfs4")]
    [InlineData("/config/local/x.db", null)]
    [InlineData("/configx/x.db", null)]
    [InlineData("/media/my disk/x.db", "fuse.sshfs")]
    [InlineData("/srv/x.db", "virtiofs")]
    public void Longest_mount_point_decides(string dbPath, string? expected)
    {
        var mounts = Mounts(
            "overlay / overlay rw 0 0",
            "/dev/sda1 /config ext4 rw 0 0",
            "server:/export /config/data nfs4 rw 0 0",
            "/dev/sdb1 /configx ext4 rw 0 0",
            "sshfs#me@host: /media/my\\040disk fuse.sshfs rw 0 0",
            "share /srv virtiofs rw 0 0");

        Assert.Equal(expected, NetworkFileSystemDetector.Detect(dbPath, mounts));
    }

    [Fact]
    public void Without_proc_mounts_there_is_no_warning() =>
        Assert.Null(NetworkFileSystemDetector.Detect("/config/x.db", Path.Combine(_dir, "missing")));

    [Fact]
    public async Task Network_file_system_is_a_warning_not_an_error()
    {
        var mounts = Mounts($"server:/x {_dir} nfs rw 0 0");
        var provider = new SqliteProvider(Path.Combine(_dir, "data", "snugshelf.db"), mounts);

        var check = await provider.CheckServerAsync(Ct);

        Assert.True(check.IsOk, string.Join(Environment.NewLine, check.Errors));
        Assert.Contains("PostgreSQL", Assert.Single(check.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Second_instance_lock_on_the_same_file_fails_until_released()
    {
        var path = Path.Combine(_dir, "snugshelf.db.instance-lock");
        await using var first = new SqliteInstanceLock(path);
        await using var second = new SqliteInstanceLock(path);

        Assert.True(await first.TryAcquireAsync(Ct));
        Assert.False(await second.TryAcquireAsync(Ct));

        await first.DisposeAsync();
        Assert.True(await second.TryAcquireAsync(Ct));
    }

    [Fact]
    public async Task Deleted_lock_file_is_taken_again()
    {
        var path = Path.Combine(_dir, "snugshelf.db.instance-lock");
        await using var instanceLock = new SqliteInstanceLock(path);
        Assert.True(await instanceLock.TryAcquireAsync(Ct));
        Assert.Equal(InstanceLockState.Held, await instanceLock.CheckAsync(Ct));

        File.Delete(path);

        Assert.Equal(InstanceLockState.Reacquired, await instanceLock.CheckAsync(Ct));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Time_is_stored_as_utc_ticks()
    {
        var converter = new UtcTicksConverter();
        var local = new DateTimeOffset(2026, 11, 18, 23, 0, 0, TimeSpan.FromHours(1));

        var ticks = (long)converter.ConvertToProvider(local)!;
        var back = (DateTimeOffset)converter.ConvertFromProvider(ticks)!;

        Assert.Equal(local.UtcTicks, ticks);
        Assert.Equal(TimeSpan.Zero, back.Offset);
        Assert.Equal(local, back);
    }
}
