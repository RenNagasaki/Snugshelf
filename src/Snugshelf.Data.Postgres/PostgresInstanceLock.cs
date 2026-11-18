using Npgsql;
using Snugshelf.Core.Data;

namespace Snugshelf.Data.Postgres;

/// <summary>
/// Start-Lock (D26, DATABASE.md): <c>pg_try_advisory_lock</c> auf einer eigenen, nicht gepoolten Verbindung. Der Lock
/// gilt, solange diese Sitzung lebt. Geht sie verloren (Postgres-Neustart, Netz), holt <see cref="CheckAsync"/> ihn
/// sofort neu, sonst meldet es <see cref="InstanceLockState.Lost"/>.
/// </summary>
public sealed class PostgresInstanceLock(string unpooledConnectionString) : IInstanceLock
{
    /// <summary>Fester Schlüssel, gilt je Datenbank ("Snugshel" als ASCII).</summary>
    public const long LockKey = 0x536E_7567_7368_656C;

    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private NpgsqlConnection? _connection;
    private bool _acquired;
    private bool _disposed;

    public async Task<bool> TryAcquireAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_acquired)
                return true;
            _acquired = await TryAcquireCoreAsync(cancellationToken).ConfigureAwait(false);
            return _acquired;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<InstanceLockState> CheckAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_acquired)
                return InstanceLockState.Lost;
            if (await IsAliveAsync(cancellationToken).ConfigureAwait(false))
                return InstanceLockState.Held;

            await CloseAsync().ConfigureAwait(false);
            try
            {
                _acquired = await TryAcquireCoreAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (NpgsqlException)
            {
                _acquired = false;
            }
            return _acquired ? InstanceLockState.Reacquired : InstanceLockState.Lost;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> TryAcquireCoreAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(unpooledConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", connection);
            command.CommandTimeout = (int)CommandTimeout.TotalSeconds;
            command.Parameters.AddWithValue("key", LockKey);
            if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true)
            {
                _connection = connection;
                return true;
            }
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        await connection.DisposeAsync().ConfigureAwait(false);
        return false;
    }

    private async Task<bool> IsAliveAsync(CancellationToken cancellationToken)
    {
        if (_connection is null)
            return false;
        try
        {
            // Hält diese Sitzung den Lock noch? (Nach einem Neustart von Postgres wäre die Verbindung ohnehin weg.)
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND pid = pg_backend_pid() AND granted AND objsubid = 1 "
                + "AND ((classid::bigint << 32) | objid::bigint) = @key",
                _connection);
            command.CommandTimeout = (int)CommandTimeout.TotalSeconds;
            command.Parameters.AddWithValue("key", LockKey);
            return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) > 0;
        }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException or TimeoutException)
        {
            return false;
        }
    }

    private async Task CloseAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
            _connection = null;
        }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _acquired = false;
            // Schließen der Sitzung gibt den Session-Lock frei.
            await CloseAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }
}
