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
/// </summary>
public sealed class AddonSecretStore(IDbContextFactory<SnugshelfDbContext> contexts, TimeProvider time)
{
    public const string KeyPrefix = "$secret:";

    public static int MaxNameLength => AddonData.MaxKeyLength - KeyPrefix.Length;

    public Task<string?> GetAsync(string addonId, string name, AddonSecretCipher cipher, CancellationToken cancellationToken) =>
        ReadAsync(addonId, null, name, cipher, cancellationToken);

    public Task<string?> GetForUserAsync(string addonId, Guid userId, string name, AddonSecretCipher cipher, CancellationToken cancellationToken) =>
        ReadAsync(addonId, userId, name, cipher, cancellationToken);

    public async Task SetAsync(string addonId, string name, string value, AddonSecretCipher cipher, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(cipher);
        var key = Key(addonId, name);
        var stored = JsonSerializer.Serialize(cipher.Protect(value));
        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await UpdateAsync(db, addonId, null, key, stored, now, cancellationToken).ConfigureAwait(false))
            return;
        db.AddonData.Add(AddonData.Create(addonId, AddonDataScope.Global, key, stored, now));
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // A concurrent writer created the row first: overwrite it.
            await using var retry = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            if (!await UpdateAsync(retry, addonId, null, key, stored, now, cancellationToken).ConfigureAwait(false))
                throw;
        }
    }

    /// <summary>Stores the user's secret; false, and nothing written, when the user does not exist (also when deleted meanwhile).</summary>
    public async Task<bool> SetForUserAsync(string addonId, Guid userId, string name, string value, AddonSecretCipher cipher, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(cipher);
        var key = Key(addonId, name);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!await UserExistsAsync(db, userId, cancellationToken).ConfigureAwait(false))
            return false;
        var stored = JsonSerializer.Serialize(cipher.Protect(value));
        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        if (await UpdateAsync(db, addonId, userId, key, stored, now, cancellationToken).ConfigureAwait(false))
            return true;
        db.AddonData.Add(AddonData.Create(addonId, AddonDataScope.User, key, stored, now, userId: userId));
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException)
        {
            // Either the user was deleted after the check (foreign key) or a concurrent writer created the row first
            // (unique index); only the second may become an update.
            await using var retry = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            if (!await UserExistsAsync(retry, userId, cancellationToken).ConfigureAwait(false))
                return false;
            if (!await UpdateAsync(retry, addonId, userId, key, stored, now, cancellationToken).ConfigureAwait(false))
                throw;
            return true;
        }
    }

    public Task<bool> DeleteAsync(string addonId, string name, CancellationToken cancellationToken) =>
        RemoveAsync(addonId, null, name, cancellationToken);

    public Task<bool> DeleteForUserAsync(string addonId, Guid userId, string name, CancellationToken cancellationToken) =>
        RemoveAsync(addonId, userId, name, cancellationToken);

    private async Task<string?> ReadAsync(string addonId, Guid? userId, string name, AddonSecretCipher cipher, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cipher);
        var key = Key(addonId, name);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var stored = await Row(db, addonId, userId, key).Select(d => d.Value).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return stored is null ? null : cipher.Unprotect(JsonSerializer.Deserialize<string>(stored)!);
    }

    private async Task<bool> RemoveAsync(string addonId, Guid? userId, string name, CancellationToken cancellationToken)
    {
        var key = Key(addonId, name);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await Row(db, addonId, userId, key).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    private static Task<bool> UserExistsAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken) =>
        db.Users.AnyAsync(u => u.Id == userId, cancellationToken);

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
