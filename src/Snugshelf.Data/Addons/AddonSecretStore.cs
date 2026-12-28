using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Addons;

/// <summary>Encryption of one addon's secrets; the host passes Data Protection with a purpose per addon.</summary>
public sealed record AddonSecretCipher(Func<string, string> Protect, Func<string, string> Unprotect);

/// <summary>
/// Addon secrets (work package scope item 1): the ciphertext as a JSON string in a <c>global</c> <c>AddonData</c> row,
/// or a <c>user</c> row for a user secret, under <see cref="KeyPrefix"/>. <see cref="AddonStoreService"/> never lists,
/// exports or counts these rows; the user deletion removes a user's rows with every other <c>AddonData</c> row of the user.
/// The overloads on a given context work in its open transaction and leave it usable when a concurrent writer was first.
/// </summary>
public sealed class AddonSecretStore(IDbContextFactory<SnugshelfDbContext> contexts, TimeProvider time)
{
    public const string KeyPrefix = "$secret:";

    public static int MaxNameLength => AddonData.MaxKeyLength - KeyPrefix.Length;

    public Task<string?> GetAsync(string addonId, string name, AddonSecretCipher cipher, CancellationToken cancellationToken) =>
        OwnAsync(db => GetAsync(db, addonId, name, cipher, cancellationToken), cancellationToken);

    public Task<string?> GetAsync(SnugshelfDbContext db, string addonId, string name, AddonSecretCipher cipher, CancellationToken cancellationToken) =>
        ReadAsync(db, addonId, null, name, cipher, cancellationToken);

    public Task<string?> GetForUserAsync(string addonId, Guid userId, string name, AddonSecretCipher cipher, CancellationToken cancellationToken) =>
        OwnAsync(db => GetForUserAsync(db, addonId, userId, name, cipher, cancellationToken), cancellationToken);

    public Task<string?> GetForUserAsync(SnugshelfDbContext db, string addonId, Guid userId, string name, AddonSecretCipher cipher,
        CancellationToken cancellationToken) =>
        ReadAsync(db, addonId, userId, name, cipher, cancellationToken);

    public Task SetAsync(string addonId, string name, string value, AddonSecretCipher cipher, CancellationToken cancellationToken) =>
        OwnAsync(db => WriteAsync(db, addonId, null, name, value, cipher, cancellationToken), cancellationToken);

    public Task SetAsync(SnugshelfDbContext db, string addonId, string name, string value, AddonSecretCipher cipher, CancellationToken cancellationToken) =>
        WriteAsync(db, addonId, null, name, value, cipher, cancellationToken);

    /// <summary>Stores the user's secret; false, and nothing written, when the user does not exist (also when deleted meanwhile).</summary>
    public Task<bool> SetForUserAsync(string addonId, Guid userId, string name, string value, AddonSecretCipher cipher, CancellationToken cancellationToken) =>
        OwnAsync(db => SetForUserAsync(db, addonId, userId, name, value, cipher, cancellationToken), cancellationToken);

    /// <inheritdoc cref="SetForUserAsync(string, Guid, string, string, AddonSecretCipher, CancellationToken)"/>
    public Task<bool> SetForUserAsync(SnugshelfDbContext db, string addonId, Guid userId, string name, string value, AddonSecretCipher cipher,
        CancellationToken cancellationToken) =>
        WriteAsync(db, addonId, userId, name, value, cipher, cancellationToken);

    public Task<bool> DeleteAsync(string addonId, string name, CancellationToken cancellationToken) =>
        OwnAsync(db => DeleteAsync(db, addonId, name, cancellationToken), cancellationToken);

    public Task<bool> DeleteAsync(SnugshelfDbContext db, string addonId, string name, CancellationToken cancellationToken) =>
        RemoveAsync(db, addonId, null, name, cancellationToken);

    public Task<bool> DeleteForUserAsync(string addonId, Guid userId, string name, CancellationToken cancellationToken) =>
        OwnAsync(db => DeleteForUserAsync(db, addonId, userId, name, cancellationToken), cancellationToken);

    public Task<bool> DeleteForUserAsync(SnugshelfDbContext db, string addonId, Guid userId, string name, CancellationToken cancellationToken) =>
        RemoveAsync(db, addonId, userId, name, cancellationToken);

    private async Task<T> OwnAsync<T>(Func<SnugshelfDbContext, Task<T>> call, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await call(db).ConfigureAwait(false);
    }

    private async Task<bool> WriteAsync(SnugshelfDbContext db, string addonId, Guid? userId, string name, string value, AddonSecretCipher cipher,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(cipher);
        var key = Key(addonId, name);
        if (!await OwnerExistsAsync(db, userId, cancellationToken).ConfigureAwait(false))
            return false;
        var stored = JsonSerializer.Serialize(cipher.Protect(value));
        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        if (await UpdateAsync(db, addonId, userId, key, stored, now, cancellationToken).ConfigureAwait(false))
            return true;
        var row = AddonData.Create(addonId, userId is null ? AddonDataScope.Global : AddonDataScope.User, key, stored, now, userId: userId);
        db.AddonData.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException)
        {
            // Either the user was deleted after the check (foreign key) or a concurrent writer created the row first
            // (unique index); only the second may become an update.
            if (!await OwnerExistsAsync(db, userId, cancellationToken).ConfigureAwait(false))
                return false;
            if (!await UpdateAsync(db, addonId, userId, key, stored, now, cancellationToken).ConfigureAwait(false))
                throw;
            return true;
        }
        finally
        {
            db.Entry(row).State = EntityState.Detached;
        }
    }

    private static async Task<string?> ReadAsync(SnugshelfDbContext db, string addonId, Guid? userId, string name, AddonSecretCipher cipher,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(cipher);
        var key = Key(addonId, name);
        var stored = await Row(db, addonId, userId, key).Select(d => d.Value).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return stored is null ? null : cipher.Unprotect(JsonSerializer.Deserialize<string>(stored)!);
    }

    private static async Task<bool> RemoveAsync(SnugshelfDbContext db, string addonId, Guid? userId, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return await Row(db, addonId, userId, Key(addonId, name)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    private static async Task<bool> OwnerExistsAsync(SnugshelfDbContext db, Guid? userId, CancellationToken cancellationToken) =>
        userId is not { } user || await db.Users.AnyAsync(u => u.Id == user, cancellationToken).ConfigureAwait(false);

    private static async Task<bool> UpdateAsync(SnugshelfDbContext db, string addonId, Guid? userId, string key, string stored, DateTimeOffset now,
        CancellationToken cancellationToken) =>
        await Row(db, addonId, userId, key)
            .ExecuteUpdateAsync(u => u.SetProperty(d => d.Value, stored).SetProperty(d => d.UpdatedAt, now).SetProperty(d => d.Version, d => d.Version + 1),
                cancellationToken).ConfigureAwait(false) > 0;

    private static IQueryable<AddonData> Row(SnugshelfDbContext db, string addonId, Guid? userId, string key) =>
        userId is { } user
            ? db.AddonData.Where(d => d.AddonId == addonId && d.Scope == AddonDataScope.User && d.UserId == user && d.Key == key)
            : db.AddonData.Where(d => d.AddonId == addonId && d.Scope == AddonDataScope.Global && d.Key == key);

    private static string Key(string addonId, string name)
    {
        AddonStoreService.ValidateAddonId(addonId);
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (name.Length > MaxNameLength)
            throw new ArgumentException($"Secret name longer than {MaxNameLength} characters.", nameof(name));
        return KeyPrefix + name;
    }
}
