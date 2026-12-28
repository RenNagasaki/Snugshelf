using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Addons;

/// <summary>Which rows of an addon a store call addresses: the scope and exactly the ids it requires.</summary>
public readonly record struct AddonStoreScope
{
    private AddonStoreScope(AddonDataScope scope, Guid? libraryId, Guid? itemId, Guid? userId)
    {
        Scope = scope;
        LibraryId = libraryId;
        ItemId = itemId;
        UserId = userId;
    }

    public AddonDataScope Scope { get; }

    public Guid? LibraryId { get; }

    public Guid? ItemId { get; }

    public Guid? UserId { get; }

    public static AddonStoreScope Global { get; } = new(AddonDataScope.Global, null, null, null);

    public static AddonStoreScope Library(Guid libraryId) => new(AddonDataScope.Library, libraryId, null, null);

    public static AddonStoreScope Item(Guid itemId) => new(AddonDataScope.Item, null, itemId, null);

    public static AddonStoreScope User(Guid userId) => new(AddonDataScope.User, null, null, userId);

    public static AddonStoreScope UserItem(Guid userId, Guid itemId) => new(AddonDataScope.UserItem, null, itemId, userId);
}

/// <summary>One stored value as an addon sees it.</summary>
public sealed record AddonStoreEntry(string Key, string Value, long Version, DateTimeOffset UpdatedAt);

public enum AddonStoreStatus
{
    Ok,
    NotFound,
    Conflict,
    StoreLimit,
}

/// <summary>Typed outcome of a store call; limits and conflicts never throw.</summary>
public sealed record AddonStoreResult(AddonStoreStatus Status, AddonStoreEntry? Entry = null)
{
    /// <summary>The <see cref="AddonStoreErrors"/> code of a refusal, <c>null</c> for <see cref="AddonStoreStatus.Ok"/>.</summary>
    public string? Code => Status switch
    {
        AddonStoreStatus.Ok => null,
        AddonStoreStatus.NotFound => AddonStoreErrors.NotFound,
        AddonStoreStatus.Conflict => AddonStoreErrors.Conflict,
        AddonStoreStatus.StoreLimit => AddonStoreErrors.StoreLimit,
        _ => throw new InvalidOperationException($"Unknown store status {Status}."),
    };
}

/// <summary>A page of a prefix listing; <see cref="NextAfterKey"/> continues it, <c>null</c> = last page.</summary>
public sealed record AddonStorePage(IReadOnlyList<AddonStoreEntry> Entries, string? NextAfterKey);

/// <summary>One user's entry of a key listed over all users.</summary>
public sealed record AddonStoreUserEntry(Guid UserId, AddonStoreEntry Entry);

/// <summary>A page of <see cref="AddonStoreService.ListUsersAsync"/>; <see cref="NextAfterUserId"/> continues it, <c>null</c> = last page.</summary>
public sealed record AddonStoreUserPage(IReadOnlyList<AddonStoreUserEntry> Entries, Guid? NextAfterUserId);

/// <summary>
/// The addon store over <c>AddonData</c> (ADDONS.md 6.2). Every call works on the context it is given, so an addon
/// callback inside a core operation reads and writes in the core transaction. Keys starting with <c>$</c> are reserved
/// for the host (<see cref="AddonSecretStore"/>): refused here, never listed and never counted.
/// </summary>
public sealed class AddonStoreService(TimeProvider time)
{
    public const int MaxValueBytes = 256 * 1024;

    public const int MaxPageSize = 500;

    /// <summary>Pass as expected version: the write only creates, an existing key is a conflict.</summary>
    public const long ExpectAbsent = -1;

    public const string ReservedKeyPrefix = "$";

    public async Task<AddonStoreResult> GetAsync(SnugshelfDbContext db, string addonId, AddonStoreScope scope, string key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ValidateAddonId(addonId);
        ValidateKey(key);
        var row = await Rows(db, addonId, scope).AsNoTracking().Where(d => d.Key == key)
            .Select(d => new AddonStoreEntry(d.Key, d.Value, d.Version, d.UpdatedAt))
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return row is null ? new AddonStoreResult(AddonStoreStatus.NotFound) : new AddonStoreResult(AddonStoreStatus.Ok, row);
    }

    /// <summary>
    /// Rows whose key starts with <paramref name="prefix"/> (empty = all), ordered by key, at most
    /// <paramref name="limit"/> (1 to <see cref="MaxPageSize"/>) after <paramref name="afterKey"/>.
    /// </summary>
    public async Task<AddonStorePage> ListAsync(SnugshelfDbContext db, string addonId, AddonStoreScope scope, string prefix, string? afterKey, int limit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(prefix);
        ValidateAddonId(addonId);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaxPageSize);
        if (prefix.StartsWith(ReservedKeyPrefix, StringComparison.Ordinal))
            throw new ArgumentException($"Keys starting with '{ReservedKeyPrefix}' are reserved for the host.", nameof(prefix));

        var query = Rows(db, addonId, scope).AsNoTracking();
        if (prefix.Length > 0)
        {
            var pattern = EscapeLike(prefix) + "%";
            // LIKE is case-insensitive on SQLite, the substring comparison keeps the prefix exact on both providers.
            query = query.Where(d => EF.Functions.Like(d.Key, pattern, LikeEscape) && d.Key.Substring(0, prefix.Length) == prefix);
        }
        if (afterKey is not null)
            query = query.Where(d => d.Key.CompareTo(afterKey) > 0);
        var rows = await query.OrderBy(d => d.Key).Take(limit + 1)
            .Select(d => new AddonStoreEntry(d.Key, d.Value, d.Version, d.UpdatedAt))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Count > limit ? new AddonStorePage(rows[..limit], rows[limit - 1].Key) : new AddonStorePage(rows, null);
    }

    /// <summary>
    /// The <c>user</c> rows of exactly <paramref name="key"/> over all users, ordered by user id, at most
    /// <paramref name="limit"/> (1 to <see cref="MaxPageSize"/>) after <paramref name="afterUserId"/>.
    /// </summary>
    public async Task<AddonStoreUserPage> ListUsersAsync(SnugshelfDbContext db, string addonId, string key, Guid? afterUserId, int limit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ValidateAddonId(addonId);
        ValidateKey(key);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaxPageSize);
        var query = db.AddonData.AsNoTracking().Where(d => d.AddonId == addonId && d.Scope == AddonDataScope.User && d.Key == key);
        if (afterUserId is { } after)
            query = query.Where(d => d.UserId!.Value.CompareTo(after) > 0);
        var rows = await query.OrderBy(d => d.UserId).Take(limit + 1)
            .Select(d => new AddonStoreUserEntry(d.UserId!.Value, new AddonStoreEntry(d.Key, d.Value, d.Version, d.UpdatedAt)))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Count > limit ? new AddonStoreUserPage(rows[..limit], rows[limit - 1].UserId) : new AddonStoreUserPage(rows, null);
    }

    /// <summary>
    /// Writes <paramref name="value"/> (JSON). <paramref name="expectedVersion"/>: <c>null</c> writes unconditionally,
    /// <see cref="ExpectAbsent"/> only creates, any other value only updates a row with exactly that <c>Version</c>.
    /// <paramref name="limitChars"/> caps the addon's total, summed inside the write transaction.
    /// </summary>
    public async Task<AddonStoreResult> SetAsync(SnugshelfDbContext db, string addonId, AddonStoreScope scope, string key, string value, long? expectedVersion,
        long limitChars, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ValidateAddonId(addonId);
        ValidateKey(key);
        ValidateJson(value);
        ArgumentOutOfRangeException.ThrowIfNegative(limitChars);
        if (Encoding.UTF8.GetByteCount(value) > MaxValueBytes)
            return new AddonStoreResult(AddonStoreStatus.StoreLimit);

        var own = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;
        await using (own)
        {
            var result = await WriteAsync(db, addonId, scope, key, value, expectedVersion, limitChars, cancellationToken).ConfigureAwait(false);
            if (own is not null && result.Status == AddonStoreStatus.Ok)
                await own.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
    }

    private async Task<AddonStoreResult> WriteAsync(SnugshelfDbContext db, string addonId, AddonStoreScope scope, string key, string value,
        long? expectedVersion, long limitChars, CancellationToken cancellationToken)
    {
        var existing = await Rows(db, addonId, scope).AsNoTracking().Where(d => d.Key == key)
            .Select(d => new { d.Id, d.Version, d.Value.Length })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (expectedVersion is { } expected && (expected == ExpectAbsent ? existing is not null : existing?.Version != expected))
            return new AddonStoreResult(AddonStoreStatus.Conflict);

        // Characters of the stored JSON, not UTF-8 bytes: neither provider measures bytes without raw SQL. One value
        // of overshoot under concurrent writers is accepted (ADDONS.md 6.2).
        var used = await TotalCharsAsync(db, addonId, cancellationToken).ConfigureAwait(false);
        if (used - (existing?.Length ?? 0) + value.Length > limitChars)
            return new AddonStoreResult(AddonStoreStatus.StoreLimit);

        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        if (existing is not null)
        {
            var updated = await db.AddonData.Where(d => d.Id == existing.Id && d.Version == existing.Version)
                .ExecuteUpdateAsync(u => u.SetProperty(d => d.Value, value).SetProperty(d => d.UpdatedAt, now).SetProperty(d => d.Version, d => d.Version + 1),
                    cancellationToken).ConfigureAwait(false);
            return updated == 0
                ? new AddonStoreResult(AddonStoreStatus.Conflict)
                : new AddonStoreResult(AddonStoreStatus.Ok, new AddonStoreEntry(key, value, existing.Version + 1, now));
        }

        var row = AddonData.Create(addonId, scope.Scope, key, value, now, scope.LibraryId, scope.ItemId, scope.UserId);
        db.AddonData.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // A concurrent writer created the key first (unique index); EF rolled back to its savepoint.
            return new AddonStoreResult(AddonStoreStatus.Conflict);
        }
        finally
        {
            // Also after a cancellation: a row left behind would go in with the next save of a shared context.
            db.Entry(row).State = EntityState.Detached;
        }
        return new AddonStoreResult(AddonStoreStatus.Ok, new AddonStoreEntry(key, value, row.Version, row.UpdatedAt));
    }

    /// <summary>Deletes the key; with <paramref name="expectedVersion"/> only a row with exactly that <c>Version</c>.</summary>
    public async Task<AddonStoreResult> DeleteAsync(SnugshelfDbContext db, string addonId, AddonStoreScope scope, string key, long? expectedVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ValidateAddonId(addonId);
        ValidateKey(key);
        var rows = Rows(db, addonId, scope).Where(d => d.Key == key);
        if (expectedVersion is { } expected)
        {
            if (await rows.Where(d => d.Version == expected).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false) > 0)
                return new AddonStoreResult(AddonStoreStatus.Ok);
            return await rows.AnyAsync(cancellationToken).ConfigureAwait(false)
                ? new AddonStoreResult(AddonStoreStatus.Conflict)
                : new AddonStoreResult(AddonStoreStatus.NotFound);
        }
        return await rows.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false) > 0
            ? new AddonStoreResult(AddonStoreStatus.Ok)
            : new AddonStoreResult(AddonStoreStatus.NotFound);
    }

    /// <summary>What counts against the addon's limit: the characters of every value except the reserved host rows.</summary>
    public static async Task<long> TotalCharsAsync(SnugshelfDbContext db, string addonId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return await db.AddonData.Where(d => d.AddonId == addonId && !d.Key.StartsWith(ReservedKeyPrefix))
            .SumAsync(d => (long)d.Value.Length, cancellationToken).ConfigureAwait(false);
    }

    private const string LikeEscape = "\\";

    internal static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    internal static IQueryable<AddonData> Rows(SnugshelfDbContext db, string addonId, AddonStoreScope scope)
    {
        var (kind, libraryId, itemId, userId) = (scope.Scope, scope.LibraryId, scope.ItemId, scope.UserId);
        return db.AddonData.Where(d => d.AddonId == addonId && d.Scope == kind && d.LibraryId == libraryId && d.ItemId == itemId && d.UserId == userId
            && !d.Key.StartsWith(ReservedKeyPrefix));
    }

    internal static void ValidateAddonId(string addonId)
    {
        ArgumentException.ThrowIfNullOrEmpty(addonId);
        if (addonId.Length > AddonState.MaxAddonIdLength)
            throw new ArgumentException($"Addon id longer than {AddonState.MaxAddonIdLength} characters.", nameof(addonId));
    }

    /// <summary>An addon key: not empty, at most <see cref="AddonData.MaxKeyLength"/>, not starting with <c>$</c>.</summary>
    public static void ValidateKey(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        if (key.Length > AddonData.MaxKeyLength)
            throw new ArgumentException($"Key longer than {AddonData.MaxKeyLength} characters.", nameof(key));
        if (key.StartsWith(ReservedKeyPrefix, StringComparison.Ordinal))
            throw new ArgumentException($"Keys starting with '{ReservedKeyPrefix}' are reserved for the host.", nameof(key));
    }

    internal static void ValidateJson(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        try
        {
            using var _ = JsonDocument.Parse(value);
        }
        catch (JsonException e)
        {
            throw new ArgumentException("The value is not valid JSON.", nameof(value), e);
        }
    }
}
