using Snugshelf.Core.Data;

namespace Snugshelf.Data.Sqlite;

/// <summary>
/// Start-Lock (D26) bei SQLite: die Datei <c>snugshelf.db.instance-lock</c> neben der DB, exklusiv geöffnet
/// (.NET nutzt auf Unix dafür <c>flock</c>, der Kernel gibt ihn beim Prozessende frei). Wird die Datei gelöscht,
/// holt <see cref="CheckAsync"/> den Lock auf einer neuen Datei.
/// </summary>
public sealed class SqliteInstanceLock(string path) : IInstanceLock
{
    private FileStream? _stream;

    public string Path { get; } = path;

    public Task<bool> TryAcquireAsync(CancellationToken cancellationToken)
    {
        if (_stream is not null)
            return Task.FromResult(true);
        _stream = TryOpen();
        return Task.FromResult(_stream is not null);
    }

    public Task<InstanceLockState> CheckAsync(CancellationToken cancellationToken)
    {
        if (_stream is null)
            return Task.FromResult(InstanceLockState.Lost);
        if (File.Exists(Path))
            return Task.FromResult(InstanceLockState.Held);

        _stream.Dispose();
        _stream = TryOpen();
        return Task.FromResult(_stream is null ? InstanceLockState.Lost : InstanceLockState.Reacquired);
    }

    private FileStream? TryOpen()
    {
        try
        {
            var stream = new FileStream(Path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            stream.SetLength(0);
            var pid = System.Text.Encoding.ASCII.GetBytes(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            stream.Write(pid);
            stream.Flush();
            return stream;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
