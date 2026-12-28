using Snugshelf.Addons.Abstractions.Items;

namespace Snugshelf.Addons.Abstractions.Http;

/// <summary>
/// A request to an operation the host declares and a first-party addon answers (contract 1.8.0,
/// <see cref="Building.IFirstPartyBuilder.HandleLegacy"/>). Such an operation may allow anonymous callers, so ask
/// <see cref="CallerId"/> first there.
/// <para>The host has already read the body by the declared schema: <see cref="AddonRequest.ReadJsonAsync{T}"/> gives that
/// value, <c>null</c> for an empty body or a JSON <c>null</c>. Invalid JSON never reaches the handler.</para>
/// </summary>
public abstract class AddonLegacyRequest : AddonRequest
{
    /// <summary>The caller's user id, <c>null</c> for an anonymous caller.</summary>
    public abstract Guid? CallerId { get; }

    /// <summary>The caller's user id.</summary>
    /// <exception cref="InvalidOperationException">The caller is anonymous.</exception>
    public sealed override Guid UserId =>
        CallerId ?? throw new InvalidOperationException("The caller is anonymous; check CallerId first.");

    /// <summary>The caller's view.</summary>
    /// <exception cref="InvalidOperationException">The caller is anonymous.</exception>
    public sealed override AddonViewer Viewer => new(UserId, IsAdmin);

    /// <summary>
    /// The public base path of the server (<c>Http:BaseUrl</c>, else the path base of the request), without a trailing
    /// slash and empty at the root. <see cref="AddonResult.Redirect"/> adds it by itself.
    /// </summary>
    public abstract string BasePath { get; }

    /// <summary>
    /// The absolute URL of <paramref name="path"/> on this server as the client reaches it: scheme and host of the
    /// request, <see cref="BasePath"/>, then the path (for example <c>/api/v1/...</c>).
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="path"/> breaks the rule of <see cref="AddonServerPath"/>.</exception>
    public string GetAbsoluteUrl(string path) => BuildAbsoluteUrl(AddonServerPath.Checked(path));

    /// <summary>Implemented by the host for <see cref="GetAbsoluteUrl"/>; <paramref name="path"/> is already checked.</summary>
    protected abstract string BuildAbsoluteUrl(string path);
}
