using Microsoft.AspNetCore.DataProtection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Data;
using Snugshelf.Data.Addons;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// Global and user secrets under the Data Protection purpose <c>addon-secret:&lt;addonId&gt;</c>, so no addon can read
/// another's.
/// </summary>
public sealed class AddonSecrets(AddonContext context, AddonSecretStore store, IDataProtectionProvider protection, AddonDbAccess access) : IAddonSecrets
{
    public const string PurposePrefix = "addon-secret:";

    private readonly AddonSecretCipher _cipher = Cipher(protection, context.Id);

    public static AddonSecretCipher Cipher(IDataProtectionProvider protection, string addonId)
    {
        ArgumentNullException.ThrowIfNull(protection);
        var protector = protection.CreateProtector(PurposePrefix + addonId);
        return new AddonSecretCipher(protector.Protect, protector.Unprotect);
    }

    /// <summary>The secrets of the same addon on <paramref name="db"/> and its transaction, until <paramref name="gate"/> closes.</summary>
    public AddonSecrets Bind(SnugshelfDbContext db, AddonBoundGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        return new AddonSecrets(context, store, protection, AddonDbAccess.Bound(db, gate));
    }

    public async Task<string?> GetAsync(string name, CancellationToken cancellationToken = default)
    {
        Check(name);
        return await access.ReadAsync(db => store.GetAsync(db, context.Id, name, _cipher, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    public async Task SetAsync(string name, string value, CancellationToken cancellationToken = default)
    {
        Check(name);
        await access.WriteAsync(async db =>
        {
            await store.SetAsync(db, context.Id, name, value, _cipher, cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        Check(name);
        return await access.WriteAsync(db => store.DeleteAsync(db, context.Id, name, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    public async Task<string?> GetForUserAsync(Guid userId, string name, CancellationToken cancellationToken = default)
    {
        Check(name);
        return await access.ReadAsync(db => store.GetForUserAsync(db, context.Id, userId, name, _cipher, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> SetForUserAsync(Guid userId, string name, string value, CancellationToken cancellationToken = default)
    {
        Check(name);
        return await access.WriteAsync(db => store.SetForUserAsync(db, context.Id, userId, name, value, _cipher, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> DeleteForUserAsync(Guid userId, string name, CancellationToken cancellationToken = default)
    {
        Check(name);
        return await access.WriteAsync(db => store.DeleteForUserAsync(db, context.Id, userId, name, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private static void Check(string name)
    {
        if (!AddonNames.IsValidLocalName(name))
            throw new ArgumentException($"Secret name '{name}' does not match {AddonNames.LocalNamePattern}.", nameof(name));
    }
}
