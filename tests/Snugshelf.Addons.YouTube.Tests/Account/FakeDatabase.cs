using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Addons.Abstractions.Notifications;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.YouTube.Tests;

internal sealed record RowId(Guid? UserId, string Area, string Name);

internal sealed record Row(string Value, long Version);

/// <summary>
/// The host's store, secrets, watched states, notifications and audit in memory with the rules the addon relies on:
/// READ COMMITTED reads, a write to a row another open transaction wrote waits for its end, versions start at 1 for every new
/// row, rows of a missing user are refused and services outside a transaction do not write inside one.
/// </summary>
internal sealed class FakeDatabase(TimeProvider time) : IAddonTransactions
{
    public const string StoreArea = "store";
    public const string SecretArea = "secret";
    public const string StateArea = "state";
    public const string NotificationArea = "notification";
    public const string AuditArea = "audit";

    private const string Unreadable = "\0unreadable";

    private readonly Lock _gate = new();
    private readonly Dictionary<RowId, Row> _rows = [];
    private readonly Dictionary<RowId, Session> _locks = [];
    private readonly AsyncLocal<Session?> _scope = new();
    private TaskCompletionSource _blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _audits;

    internal sealed class Session
    {
        public Dictionary<RowId, Row?> Changes { get; } = [];

        public TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public HashSet<Guid> Users { get; } = [];

    /// <summary>Runs before a write looks at its row, outside the transaction of the writer.</summary>
    public Func<RowId, Task>? BeforeWrite { get; set; }

    /// <summary>Runs after a write, outside the transaction of the writer, which still holds the row.</summary>
    public Func<RowId, Task>? AfterWrite { get; set; }

    /// <summary>No value may grow any more.</summary>
    public bool IsFull { get; set; }

    public int Commits { get; private set; }

    public bool InTransaction => _scope.Value is not null;

    public IAddonStore Store => new BoundStore(this, null);

    public IAddonSecrets Secrets => new BoundSecrets(this, null);

    public IAddonFeedStates States => new BoundStates(this, null);

    /// <summary>Done as soon as a writer waits for the row of another transaction.</summary>
    public Task Blocked
    {
        get
        {
            lock (_gate)
                return _blocked.Task;
        }
    }

    public IReadOnlyList<string> Names(Guid? userId, string area)
    {
        lock (_gate)
            return [.. _rows.Keys.Where(r => r.UserId == userId && r.Area == area).Select(r => r.Name).Order(StringComparer.Ordinal)];
    }

    public Row? Committed(Guid? userId, string area, string name)
    {
        lock (_gate)
            return _rows.GetValueOrDefault(new RowId(userId, area, name));
    }

    public IReadOnlyList<string> Audits
    {
        get
        {
            lock (_gate)
                return [.. _rows.Where(r => r.Key.Area == AuditArea).OrderBy(r => r.Key.Name, StringComparer.Ordinal).Select(r => r.Value.Value)];
        }
    }

    public void Put(Guid? userId, string area, string name, string value)
    {
        lock (_gate)
            _rows[new RowId(userId, area, name)] = new Row(value, (_rows.GetValueOrDefault(new RowId(userId, area, name))?.Version ?? 0) + 1);
    }

    public void PutUnreadableSecret(Guid? userId, string name) => Put(userId, SecretArea, name, Unreadable);

    public void RemoveUser(Guid userId)
    {
        lock (_gate)
        {
            Users.Remove(userId);
            foreach (var row in _rows.Keys.Where(r => r.UserId == userId).ToList())
                _rows.Remove(row);
        }
    }

    public async Task<bool> RunAsync(Func<AddonTransaction, CancellationToken, Task<bool>> callback, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RefuseInside();
        var session = new Session();
        var commit = false;
        try
        {
            commit = await InScopeAsync(session, () => callback(Bind(session), cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch
        {
            commit = false;
            throw;
        }
        finally
        {
            End(session, commit);
        }
        return commit;
    }

    /// <summary>Runs something as if another request did it, not the transaction it is called from.</summary>
    public async Task OutsideAsync(Func<Task> action)
    {
        _scope.Value = null;
        await action();
    }

    private AddonTransaction Bind(Session session) =>
        new(new BoundStore(this, session), new BoundSecrets(this, session), new BoundAudit(this, session), new BoundStates(this, session),
            new BoundNotifications(this, session));

    private async Task<bool> InScopeAsync(Session session, Func<Task<bool>> action)
    {
        _scope.Value = session;
        return await action();
    }

    private void End(Session session, bool commit)
    {
        lock (_gate)
        {
            foreach (var (id, row) in session.Changes)
            {
                _locks.Remove(id);
                if (!commit)
                    continue;
                if (row is null)
                    _rows.Remove(id);
                else
                    _rows[id] = row;
            }
            if (commit)
                Commits++;
            _blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        session.Ended.SetResult();
    }

    private void RefuseInside()
    {
        if (InTransaction)
            throw new InvalidOperationException("Only the services of the transaction write inside it.");
    }

    private Row? Read(Session? session, RowId id)
    {
        lock (_gate)
            return session is not null && session.Changes.TryGetValue(id, out var changed) ? changed : _rows.GetValueOrDefault(id);
    }

    private List<RowId> Find(Session? session, Func<RowId, bool> match)
    {
        lock (_gate)
            return [.. _rows.Keys.Concat(session?.Changes.Keys ?? Enumerable.Empty<RowId>()).Distinct().Where(match).Where(id => Read(session, id) is not null)];
    }

    private async Task<T> WriteAsync<T>(Session? session, RowId id, Func<Row?, (T Result, bool Write, string? Value)> decide, CancellationToken cancellationToken)
    {
        if (session is null)
            RefuseInside();
        else if (session.Ended.Task.IsCompleted)
            throw new InvalidOperationException("The transaction has ended.");
        if (BeforeWrite is { } before)
            await OutsideAsync(() => before(id));
        while (true)
        {
            var (other, written, result) = TryWrite(session, id, decide);
            if (other is null)
            {
                if (written && AfterWrite is { } after)
                    await OutsideAsync(() => after(id));
                return result;
            }
            await other.WaitAsync(cancellationToken);
        }
    }

    private (Task? Other, bool Written, T Result) TryWrite<T>(Session? session, RowId id, Func<Row?, (T Result, bool Write, string? Value)> decide)
    {
        lock (_gate)
        {
            if (_locks.TryGetValue(id, out var owner) && owner != session)
            {
                _blocked.TrySetResult();
                return (owner.Ended.Task, false, default!);
            }
            var row = Read(session, id);
            var (result, write, value) = decide(row);
            if (!write)
                return (null, false, result);
            var changed = value is null ? null : new Row(value, (row?.Version ?? 0) + 1);
            if (session is not null)
            {
                session.Changes[id] = changed;
                _locks[id] = session;
            }
            else if (changed is null)
            {
                _rows.Remove(id);
            }
            else
            {
                _rows[id] = changed;
            }
            return (null, true, result);
        }
    }

    private sealed class BoundStore(FakeDatabase db, Session? session) : IAddonStore
    {
        public Task<AddonStoreEntry?> GetAsync(AddonStoreTarget target, string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(db.Read(session, Id(target, key)) is { } row ? Entry(target, key, row) : null);

        public Task<AddonStorePage> ListAsync(AddonStoreTarget target, string keyPrefix, string? afterKey = null, int limit = 100,
            CancellationToken cancellationToken = default)
        {
            var all = db.Find(session, id => id.Area == StoreArea && id.UserId == target.UserId && id.Name.StartsWith(keyPrefix, StringComparison.Ordinal)
                && string.CompareOrdinal(id.Name, afterKey) > 0).OrderBy(id => id.Name, StringComparer.Ordinal).ToList();
            return Task.FromResult(new AddonStorePage([.. all.Take(limit).Select(id => Entry(target, id.Name, db.Read(session, id)!))],
                all.Count > limit ? all[limit - 1].Name : null));
        }

        public Task<AddonStoreUserPage> ListUsersAsync(string key, Guid? afterUserId = null, int limit = 100, CancellationToken cancellationToken = default)
        {
            var all = db.Find(session, id => id.Area == StoreArea && id.Name == key && id.UserId is { } user && (afterUserId is not { } after || user.CompareTo(after) > 0))
                .OrderBy(id => id.UserId).ToList();
            return Task.FromResult(new AddonStoreUserPage(
                [.. all.Take(limit).Select(id => Entry(AddonStoreTarget.User(id.UserId!.Value), key, db.Read(session, id)!))],
                all.Count > limit ? all[limit - 1].UserId : null));
        }

        public Task<AddonStoreWriteResult> SetAsync(AddonStoreTarget target, string key, JsonElement value, long? expectedVersion = null,
            CancellationToken cancellationToken = default)
        {
            var json = value.GetRawText();
            return db.WriteAsync(session, Id(target, key), row =>
            {
                if (Encoding.UTF8.GetByteCount(json) > IAddonStore.MaxValueBytes)
                    return (new AddonStoreWriteResult(AddonStoreStatus.StoreLimit), false, null);
                if (expectedVersion is { } expected && (expected == AddonStoreVersions.Absent ? row is not null : row?.Version != expected))
                    return (new AddonStoreWriteResult(AddonStoreStatus.Conflict), false, null);
                if (db.IsFull && json.Length > (row?.Value.Length ?? 0))
                    return (new AddonStoreWriteResult(AddonStoreStatus.StoreLimit), false, null);
                if (target.UserId is { } user && !db.Users.Contains(user))
                    return (new AddonStoreWriteResult(AddonStoreStatus.Conflict), false, null);
                return (new AddonStoreWriteResult(AddonStoreStatus.Ok, (row?.Version ?? 0) + 1), true, json);
            }, cancellationToken);
        }

        public Task<AddonStoreStatus> DeleteAsync(AddonStoreTarget target, string key, long? expectedVersion = null, CancellationToken cancellationToken = default) =>
            db.WriteAsync(session, Id(target, key), row =>
            {
                if (row is null)
                    return (AddonStoreStatus.NotFound, false, null);
                return expectedVersion is { } expected && row.Version != expected
                    ? (AddonStoreStatus.Conflict, false, null)
                    : (AddonStoreStatus.Ok, true, (string?)null);
            }, cancellationToken);

        private static RowId Id(AddonStoreTarget target, string key) => new(target.UserId, StoreArea, key);

        private static AddonStoreEntry Entry(AddonStoreTarget target, string key, Row row)
        {
            using var json = JsonDocument.Parse(row.Value);
            return new AddonStoreEntry(target, key, json.RootElement.Clone(), row.Version, default);
        }
    }

    private sealed class BoundSecrets(FakeDatabase db, Session? session) : IAddonSecrets
    {
        public Task<string?> GetAsync(string name, CancellationToken cancellationToken = default) => Read(null, name);

        public Task SetAsync(string name, string value, CancellationToken cancellationToken = default) =>
            db.WriteAsync(session, Id(null, name), _ => (true, true, (string?)value), cancellationToken);

        public Task<bool> DeleteAsync(string name, CancellationToken cancellationToken = default) => Delete(null, name, cancellationToken);

        public Task<string?> GetForUserAsync(Guid userId, string name, CancellationToken cancellationToken = default) => Read(userId, name);

        public Task<bool> SetForUserAsync(Guid userId, string name, string value, CancellationToken cancellationToken = default) =>
            db.WriteAsync(session, Id(userId, name), _ => db.Users.Contains(userId) ? (true, true, (string?)value) : (false, false, null), cancellationToken);

        public Task<bool> DeleteForUserAsync(Guid userId, string name, CancellationToken cancellationToken = default) => Delete(userId, name, cancellationToken);

        private Task<string?> Read(Guid? userId, string name)
        {
            var value = db.Read(session, Id(userId, name))?.Value;
            return value == Unreadable ? Task.FromException<string?>(new CryptographicException("unreadable")) : Task.FromResult(value);
        }

        private Task<bool> Delete(Guid? userId, string name, CancellationToken cancellationToken) =>
            db.WriteAsync(session, Id(userId, name), row => (row is not null, row is not null, (string?)null), cancellationToken);

        private static RowId Id(Guid? userId, string name) => new(userId, SecretArea, name);
    }

    private sealed class BoundStates(FakeDatabase db, Session? session) : IAddonFeedStates
    {
        public Task<IReadOnlyList<AddonFeedState>> GetAsync(Guid userId, IReadOnlyCollection<string> externalIds, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<AddonFeedStatePage> ListAsync(Guid userId, string? afterExternalId = null, int limit = 100, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<AddonFeedState?> SetAsync(Guid userId, string externalId, bool? watched, int? positionSeconds, CancellationToken cancellationToken = default)
        {
            var now = db.Now;
            return db.WriteAsync(session, new RowId(userId, StateArea, externalId),
                _ => ((AddonFeedState?)new AddonFeedState(externalId, watched == true ? now : null, positionSeconds, now), true, (string?)"state"), cancellationToken);
        }

        public Task<int> DeleteForUserAsync(Guid userId, CancellationToken cancellationToken = default) =>
            db.DeleteAllAsync(session, id => id.UserId == userId && id.Area == StateArea, cancellationToken);

        public Task<int> DeleteOlderThanAsync(DateTimeOffset before, int limit = IAddonFeedStates.MaxPageSize, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class BoundNotifications(FakeDatabase db, Session? session) : IAddonNotifications
    {
        public Task<bool> PublishAsync(AddonNotificationDraft draft, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Not inside a transaction.");

        public Task<AddonNotificationPage> ListAsync(string kind, Guid? afterId = null, int limit = 100, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<int> DeleteAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<int> DeleteForUserAsync(Guid userId, string kind, CancellationToken cancellationToken = default) =>
            db.DeleteAllAsync(session, id => id.UserId == userId && id.Area == NotificationArea && id.Name.StartsWith(kind + ":", StringComparison.Ordinal), cancellationToken);
    }

    private sealed class BoundAudit(FakeDatabase db, Session session) : IAddonAudit
    {
        public Task WriteAsync(string name, JsonObject? detail = null, Guid? userId = null, Guid? actorId = null, CancellationToken cancellationToken = default)
        {
            var order = Interlocked.Increment(ref db._audits).ToString("D4", CultureInfo.InvariantCulture);
            return db.WriteAsync(session, new RowId(null, AuditArea, order), _ => (true, true, (string?)$"{name} {detail?.ToJsonString() ?? "{}"} {userId} {actorId}"),
                cancellationToken);
        }
    }

    private DateTimeOffset Now => time.GetUtcNow();

    private async Task<int> DeleteAllAsync(Session? session, Func<RowId, bool> match, CancellationToken cancellationToken)
    {
        var deleted = 0;
        foreach (var id in Find(session, match))
            deleted += await WriteAsync(session, id, row => (row is null ? 0 : 1, row is not null, (string?)null), cancellationToken);
        return deleted;
    }
}
