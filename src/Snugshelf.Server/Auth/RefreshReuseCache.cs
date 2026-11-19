using System.Collections.Concurrent;

namespace Snugshelf.Server.Auth;

/// <summary>
/// Klartext des Nachfolgers für das Reuse-Intervall (D29): nur im Speicher (eine Instanz, D26), in der DB stehen nur
/// Hashes. Schlüssel ist das ersetzte Token. Logout, Reuse-Erkennung und jede neue Generation löschen die Einträge
/// sofort, nach einem Neustart fehlen sie (dann <c>auth.refresh_retry_unavailable</c>).
/// </summary>
public sealed class RefreshReuseCache(TimeProvider time)
{
    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();

    public sealed record Entry(Guid SuccessorId, string Plaintext, DateTimeOffset SuccessorExpiresAt, Guid FamilyId, Guid DeviceId, Guid UserId, DateTimeOffset Until);

    public void Put(Guid replacedTokenId, Entry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var now = time.GetUtcNow();
        foreach (var (key, stale) in _entries)
        {
            if (stale.Until < now)
                _entries.TryRemove(key, out _);
        }
        _entries[replacedTokenId] = entry;
    }

    /// <summary>Der Nachfolger, solange das Intervall läuft.</summary>
    public Entry? Find(Guid replacedTokenId) =>
        _entries.TryGetValue(replacedTokenId, out var entry) && entry.Until >= time.GetUtcNow() ? entry : null;

    public void RemoveFamily(Guid familyId) => RemoveWhere(e => e.FamilyId == familyId);

    public void RemoveDevice(Guid deviceId) => RemoveWhere(e => e.DeviceId == deviceId);

    public void RemoveUser(Guid userId) => RemoveWhere(e => e.UserId == userId);

    public void Clear() => _entries.Clear();

    internal int Count => _entries.Count;

    private void RemoveWhere(Func<Entry, bool> predicate)
    {
        foreach (var (key, entry) in _entries)
        {
            if (predicate(entry))
                _entries.TryRemove(key, out _);
        }
    }
}
