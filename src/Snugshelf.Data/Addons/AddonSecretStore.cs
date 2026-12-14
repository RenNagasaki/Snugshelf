using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Addons;

/// <summary>Encryption of one addon's secrets; the host passes Data Protection with a purpose per addon.</summary>
public sealed record AddonSecretCipher(Func<string, string> Protect, Func<string, string> Unprotect);

/// <summary>
/// Addon secrets (work package scope item 1): the ciphertext as a JSON string in a <c>global</c> <c>AddonData</c> row
/// under <see cref="KeyPrefix"/>. <see cref="AddonStoreService"/> never lists, exports or counts these rows.
/// </summary>
public sealed class AddonSecretStore(IDbContextFactory<SnugshelfDbContext> contexts, TimeProvider time)
{
    public const string KeyPrefix = "$secret:";

    public static int MaxNameLength => AddonData.MaxKeyLength - KeyPrefix.Length;

    public async Task<string?> GetAsync(string addonId, string name, AddonSecretCipher cipher, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cipher);
        var key = Key(addonId, name);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var stored = await Row(db, addonId, key).Select(d => d.Value).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return stored is null ? null : cipher.Unprotect(JsonSerializer.Deserialize<string>(stored)!);
    }

    public async Task SetAsync(string addonId, string name, string value, AddonSecretCipher cipher, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(cipher);
        var key = Key(addonId, name);
        var stored = JsonSerializer.Serialize(cipher.Protect(value));
        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await UpdateAsync(db, addonId, key, stored, now, cancellationToken).ConfigureAwait(false))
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
            if (!await UpdateAsync(retry, addonId, key, stored, now, cancellationToken).ConfigureAwait(false))
                throw;
        }
    }

    public async Task<bool> DeleteAsync(string addonId, string name, CancellationToken cancellationToken)
    {
        var key = Key(addonId, name);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await Row(db, addonId, key).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    private static async Task<bool> UpdateAsync(SnugshelfDbContext db, string addonId, string key, string stored, DateTimeOffset now, CancellationToken cancellationToken) =>
        await Row(db, addonId, key)
            .ExecuteUpdateAsync(u => u.SetProperty(d => d.Value, stored).SetProperty(d => d.UpdatedAt, now).SetProperty(d => d.Version, d => d.Version + 1),
                cancellationToken).ConfigureAwait(false) > 0;

    private static IQueryable<AddonData> Row(SnugshelfDbContext db, string addonId, string key) =>
        db.AddonData.Where(d => d.AddonId == addonId && d.Scope == AddonDataScope.Global && d.Key == key);

    private static string Key(string addonId, string name)
    {
        AddonStoreService.ValidateAddonId(addonId);
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (name.Length > MaxNameLength)
            throw new ArgumentException($"Secret name longer than {MaxNameLength} characters.", nameof(name));
        return KeyPrefix + name;
    }
}
