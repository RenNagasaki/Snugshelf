namespace Snugshelf.Server.Addons;

/// <summary>
/// Problem and notice codes of the addon loader and the addon API (plan <c>m8-addon-loader</c>). The store codes and
/// <c>addon.failed</c> live in <c>Snugshelf.Data.Addons.AddonStoreErrors</c>; <see cref="Failed"/> repeats that value.
/// </summary>
public static class AddonErrors
{
    /// <summary>Notice: an enabled addon failed a load check; scope = addon id, the message is the reason.</summary>
    public const string LoadFailed = "addon.load_failed";

    /// <summary>Notice: a folder below <c>/config/addons</c> has no <c>AddonState</c> row; scope = folder name.</summary>
    public const string FolderWithoutState = "addon.folder_without_state";

    /// <summary>Notice: an addon's event handler, rule, timer or step threw (at most one per addon and hour); scope = addon id.</summary>
    public const string HandlerFailed = "addon.handler_failed";

    /// <summary>409 and notice: an addon threw inside a core operation, which was rolled back; the addon id is in <see cref="AddonIdExtension"/>.</summary>
    public const string Failed = Snugshelf.Data.Addons.AddonStoreErrors.Failed;

    /// <summary>404: the addon id is unknown or the addon is not loaded.</summary>
    public const string NotFound = "addon.not_found";

    /// <summary>409: the feature is switched off or needs an addon that is not loaded.</summary>
    public const string FeatureUnavailable = "feature.unavailable";

    /// <summary>409: the server is busy with an operation that must not be interrupted (a running backup).</summary>
    public const string ServerBusy = "server.busy";

    /// <summary>Problem extension naming the addon a core problem concerns (D173); never part of <c>detail</c>.</summary>
    public const string AddonIdExtension = "addonId";

    /// <summary>The problem extensions of a core problem about <paramref name="addonId"/>.</summary>
    public static IReadOnlyDictionary<string, object?> Concerning(string addonId)
    {
        ArgumentException.ThrowIfNullOrEmpty(addonId);
        return new Dictionary<string, object?>(StringComparer.Ordinal) { [AddonIdExtension] = addonId };
    }
}
