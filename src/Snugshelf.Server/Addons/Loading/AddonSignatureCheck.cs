using Microsoft.EntityFrameworkCore;
using Snugshelf.Data;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Addons.Packages;

namespace Snugshelf.Server.Addons.Loading;

/// <summary>The version folder to check and the trust values the row stores for it (installed or pending).</summary>
public sealed record AddonSignatureSubject(string AddonId, string Folder, string? ContentDigest, string? PublisherKey, bool UnsignedConfirmed, bool Pending);

public enum AddonSignatureOutcome
{
    Ok,

    /// <summary>The addon must not load and fails with <see cref="AddonSignatureState.Reason"/>.</summary>
    Refused,

    /// <summary>Unsigned and not confirmed, or its key lost trust: status <c>awaiting-confirmation</c>, no failure notice.</summary>
    AwaitingConfirmation,
}

/// <summary>Result of the signature state check (ADDONS.md 7): <see cref="Reason"/> is set when the addon must not load.</summary>
public sealed record AddonSignatureState(AddonSignatureOutcome Outcome, string? Reason = null)
{
    public static AddonSignatureState Ok { get; } = new(AddonSignatureOutcome.Ok);
}

/// <summary>The signature state of an installed addon version at load (ADDONS.md 4.2, 7.3; work package scope item 9).</summary>
public interface IAddonSignatureCheck
{
    Task<AddonSignatureState> CheckAsync(AddonSignatureSubject subject, CancellationToken cancellationToken);
}

/// <summary>
/// Recomputes the content digest of the folder (new, removed and changed files all count) and compares it with the
/// stored one; a signed version needs its key still trusted, an unsigned one the admin's confirmation. A row from
/// before the installer has no digest: it is computed and stored, so later changes are caught. Trust comes from
/// <see cref="IAddonTrust"/>: a <c>snugshelf.*</c> version trusts exactly the bundle key, every other exactly the trusted rows.
/// </summary>
public sealed class ContentSignatureCheck(IDbContextFactory<SnugshelfDbContext> contexts, IAddonTrust trust) : IAddonSignatureCheck
{
    public const string FilesChanged = "The files changed since the install.";

    public async Task<AddonSignatureState> CheckAsync(AddonSignatureSubject subject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        AddonContent? content;
        try
        {
            content = await AddonContentDigest.FromFolderAsync(subject.Folder, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException)
        {
            content = null;
        }
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (subject.ContentDigest is null)
        {
            // Without addon.json there is nothing to store; the manifest check names the missing file.
            if (content is not null && !subject.Pending)
            {
                await db.AddonStates.Where(a => a.AddonId == subject.AddonId && a.ContentDigest == null)
                    .ExecuteUpdateAsync(u => u.SetProperty(a => a.ContentDigest, content.Digest), cancellationToken).ConfigureAwait(false);
            }
        }
        else if (content is null || !string.Equals(content.Digest, subject.ContentDigest, StringComparison.Ordinal))
        {
            return new AddonSignatureState(AddonSignatureOutcome.Refused, FilesChanged);
        }

        if (subject.PublisherKey is { } fingerprint)
        {
            var trusted = (await trust.ReadAsync(cancellationToken).ConfigureAwait(false)).IsTrusted(subject.AddonId, fingerprint);
            return trusted
                ? AddonSignatureState.Ok
                : new AddonSignatureState(AddonSignatureOutcome.AwaitingConfirmation,
                    $"The key {fingerprint} that signed this version is no longer trusted; confirm the addon as unsigned or trust the key again.");
        }
        return subject.UnsignedConfirmed
            ? AddonSignatureState.Ok
            : new AddonSignatureState(AddonSignatureOutcome.AwaitingConfirmation, "The addon is unsigned and waits for an admin's confirmation.");
    }
}
