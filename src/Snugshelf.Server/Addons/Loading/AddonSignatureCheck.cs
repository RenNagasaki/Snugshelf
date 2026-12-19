namespace Snugshelf.Server.Addons.Loading;

/// <summary>Result of the signature state check (ADDONS.md 7): <see cref="Reason"/> is set when the addon must not load.</summary>
public sealed record AddonSignatureState(bool Confirmed, string? Reason = null)
{
    public static AddonSignatureState Ok { get; } = new(true);
}

/// <summary>
/// The signature state of an installed addon (ADDONS.md 4.2, 7.3). The installation plan fills it; until then every
/// addon with a state row counts as confirmed (D160).
/// </summary>
public interface IAddonSignatureCheck
{
    Task<AddonSignatureState> CheckAsync(string addonId, string folder, CancellationToken cancellationToken);
}

public sealed class ConfirmedSignatureCheck : IAddonSignatureCheck
{
    public Task<AddonSignatureState> CheckAsync(string addonId, string folder, CancellationToken cancellationToken) =>
        Task.FromResult(AddonSignatureState.Ok);
}
