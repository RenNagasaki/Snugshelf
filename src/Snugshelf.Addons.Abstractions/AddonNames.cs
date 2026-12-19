namespace Snugshelf.Addons.Abstractions;

/// <summary>
/// The rule for local names of every contribution (job, timer, lock, client event, audit kind, setting, hub, step,
/// health check, meter, export part, notice code): the host prefixes them with the addon id, so
/// <c>&lt;addonId&gt;:&lt;name&gt;</c> fits 200 characters. The host refuses an addon with an invalid name at load.
/// </summary>
public static class AddonNames
{
    /// <summary>The rule as a regular expression, for documentation and manifests.</summary>
    public const string LocalNamePattern = "^[a-z0-9][a-z0-9-]{0,63}$";

    public const int MaxLocalNameLength = 64;

    /// <summary>True when <paramref name="name"/> matches <see cref="LocalNamePattern"/>.</summary>
    public static bool IsValidLocalName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxLocalNameLength || name[0] == '-')
            return false;
        foreach (var c in name)
        {
            if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '-'))
                return false;
        }
        return true;
    }
}
