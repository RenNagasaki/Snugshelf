using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Data;
using DataStore = Snugshelf.Data.Addons;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// <see cref="IAddonStore"/> of one addon over <see cref="DataStore.AddonStoreService"/> (work package scope item 5).
/// Standalone (the addon's services) every call opens its own context; bound (<c>Bind</c>) it works on the context
/// and transaction of a core operation (purge, merge, user deletion, housekeeping, restore follow-up, store upgrade).
/// </summary>
public sealed class AddonStore : IAddonStore
{
    private readonly string _addonId;
    private readonly DataStore.AddonStoreService _service;
    private readonly AddonDbAccess _access;
    private readonly long _limitChars;

    private AddonStore(string addonId, DataStore.AddonStoreService service, AddonDbAccess access, long limitChars)
    {
        _addonId = addonId;
        _service = service;
        _access = access;
        _limitChars = limitChars;
    }

    public static AddonStore Standalone(string addonId, DataStore.AddonStoreService service, IDbContextFactory<SnugshelfDbContext> contexts, long limitChars) =>
        new(addonId, service, AddonDbAccess.Own(contexts), limitChars);

    /// <summary>A store of the same addon on <paramref name="db"/>, for callbacks inside a core transaction.</summary>
    public AddonStore Bind(SnugshelfDbContext db) => new(_addonId, _service, AddonDbAccess.Bound(db, null), _limitChars);

    /// <summary>A store of the same addon on <paramref name="db"/> and its transaction, until <paramref name="gate"/> closes.</summary>
    public AddonStore Bind(SnugshelfDbContext db, AddonBoundGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        return new AddonStore(_addonId, _service, AddonDbAccess.Bound(db, gate), _limitChars);
    }

    public async Task<AddonStoreEntry?> GetAsync(AddonStoreTarget target, string key, CancellationToken cancellationToken = default)
    {
        Check(key);
        var result = await _access.ReadAsync(db => _service.GetAsync(db, _addonId, Scope(target), key, cancellationToken), cancellationToken).ConfigureAwait(false);
        return result.Entry is { } entry ? ToEntry(target, entry) : null;
    }

    public async Task<AddonStorePage> ListAsync(AddonStoreTarget target, string keyPrefix, string? afterKey = null, int limit = 100,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keyPrefix);
        var page = await _access.ReadAsync(db => _service.ListAsync(db, _addonId, Scope(target), keyPrefix, afterKey, limit, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        return new AddonStorePage([.. page.Entries.Select(e => ToEntry(target, e))], page.NextAfterKey);
    }

    public async Task<AddonStoreUserPage> ListUsersAsync(string key, Guid? afterUserId = null, int limit = 100, CancellationToken cancellationToken = default)
    {
        Check(key);
        var page = await _access.ReadAsync(db => _service.ListUsersAsync(db, _addonId, key, afterUserId, limit, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        return new AddonStoreUserPage([.. page.Entries.Select(e => ToEntry(AddonStoreTarget.User(e.UserId), e.Entry))], page.NextAfterUserId);
    }

    public async Task<AddonStoreWriteResult> SetAsync(AddonStoreTarget target, string key, JsonElement value, long? expectedVersion = null,
        CancellationToken cancellationToken = default)
    {
        Check(key);
        if (value.ValueKind == JsonValueKind.Undefined)
            throw new ArgumentException("The value is undefined; pass a JSON value.", nameof(value));
        var result = await _access.WriteAsync(db => _service.SetAsync(db, _addonId, Scope(target), key, value.GetRawText(), Expected(expectedVersion), _limitChars,
            cancellationToken), cancellationToken).ConfigureAwait(false);
        return new AddonStoreWriteResult(Status(result.Status), result.Entry?.Version);
    }

    public async Task<AddonStoreStatus> DeleteAsync(AddonStoreTarget target, string key, long? expectedVersion = null, CancellationToken cancellationToken = default)
    {
        Check(key);
        var result = await _access.WriteAsync(db => _service.DeleteAsync(db, _addonId, Scope(target), key, Expected(expectedVersion), cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        return Status(result.Status);
    }

    private static void Check(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        DataStore.AddonStoreService.ValidateKey(key);
    }

    private static long? Expected(long? expectedVersion) =>
        expectedVersion == AddonStoreVersions.Absent ? DataStore.AddonStoreService.ExpectAbsent : expectedVersion;

    public static DataStore.AddonStoreScope Scope(AddonStoreTarget target) => target.Scope switch
    {
        AddonStoreScope.Global => DataStore.AddonStoreScope.Global,
        AddonStoreScope.Library => DataStore.AddonStoreScope.Library(Required(target.LibraryId)),
        AddonStoreScope.Item => DataStore.AddonStoreScope.Item(Required(target.ItemId)),
        AddonStoreScope.User => DataStore.AddonStoreScope.User(Required(target.UserId)),
        AddonStoreScope.UserItem => DataStore.AddonStoreScope.UserItem(Required(target.UserId), Required(target.ItemId)),
        _ => throw new ArgumentException($"Unknown store scope {target.Scope}; build targets through AddonStoreTarget.", nameof(target)),
    };

    private static Guid Required(Guid? id) =>
        id ?? throw new ArgumentException("The store target misses an id; build targets through AddonStoreTarget.", nameof(id));

    public static AddonStoreEntry ToEntry(AddonStoreTarget target, DataStore.AddonStoreEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        using var document = JsonDocument.Parse(entry.Value);
        return new AddonStoreEntry(target, entry.Key, document.RootElement.Clone(), entry.Version, entry.UpdatedAt);
    }

    private static AddonStoreStatus Status(DataStore.AddonStoreStatus status) => status switch
    {
        DataStore.AddonStoreStatus.Ok => AddonStoreStatus.Ok,
        DataStore.AddonStoreStatus.NotFound => AddonStoreStatus.NotFound,
        DataStore.AddonStoreStatus.Conflict => AddonStoreStatus.Conflict,
        DataStore.AddonStoreStatus.StoreLimit => AddonStoreStatus.StoreLimit,
        _ => throw new InvalidOperationException($"Unknown store status {status}."),
    };
}
