using Microsoft.AspNetCore.DataProtection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Data.Addons;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// Global and user secrets under the Data Protection purpose <c>addon-secret:&lt;addonId&gt;</c>, so no addon can read
/// another's.
/// </summary>
public sealed class AddonSecrets(AddonContext context, AddonSecretStore store, IDataProtectionProvider protection) : IAddonSecrets
{
    public const string PurposePrefix = "addon-secret:";

    private readonly AddonSecretCipher _cipher = Cipher(protection, context.Id);

    public static AddonSecretCipher Cipher(IDataProtectionProvider protection, string addonId)
    {
        ArgumentNullException.ThrowIfNull(protection);
        var protector = protection.CreateProtector(PurposePrefix + addonId);
        return new AddonSecretCipher(protector.Protect, protector.Unprotect);
    }

    public Task<string?> GetAsync(string name, CancellationToken cancellationToken = default) =>
        store.GetAsync(context.Id, Checked(name), _cipher, cancellationToken);

    public Task SetAsync(string name, string value, CancellationToken cancellationToken = default) =>
        store.SetAsync(context.Id, Checked(name), value, _cipher, cancellationToken);

    public Task<bool> DeleteAsync(string name, CancellationToken cancellationToken = default) =>
        store.DeleteAsync(context.Id, Checked(name), cancellationToken);

    public Task<string?> GetForUserAsync(Guid userId, string name, CancellationToken cancellationToken = default) =>
        store.GetForUserAsync(context.Id, userId, Checked(name), _cipher, cancellationToken);

    public Task<bool> SetForUserAsync(Guid userId, string name, string value, CancellationToken cancellationToken = default) =>
        store.SetForUserAsync(context.Id, userId, Checked(name), value, _cipher, cancellationToken);

    public Task<bool> DeleteForUserAsync(Guid userId, string name, CancellationToken cancellationToken = default) =>
        store.DeleteForUserAsync(context.Id, userId, Checked(name), cancellationToken);

    private static string Checked(string name) =>
        AddonNames.IsValidLocalName(name) ? name : throw new ArgumentException($"Secret name '{name}' does not match {AddonNames.LocalNamePattern}.", nameof(name));
}
