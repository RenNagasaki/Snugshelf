using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.Settings;
using Snugshelf.Core.Data;

namespace Snugshelf.Server.Addons.Hosting;

// The host services of the contract (IAddonBuilder documentation), one instance per addon in its own service provider.
// Each refuses names the addon did not register, so an addon cannot reach another addon's or a core contribution. A service
// that writes to the database has its own file and throws inside AddonTransactionScope unless it is bound to a transaction.

public sealed class AddonLocks(AddonContext context, AddonContributions contributions, IJobLock locks) : IAddonLocks
{
    public Task<IAsyncDisposable> AcquireAsync(IEnumerable<string> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var list = keys.ToList();
        list.ForEach(Check);
        return locks.AcquireAllAsync(list, cancellationToken);
    }

    public Task<IAsyncDisposable?> TryAcquireAsync(string key, CancellationToken cancellationToken)
    {
        Check(key);
        return locks.TryAcquireAsync(key, cancellationToken);
    }

    private void Check(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        bool own;
        try
        {
            own = JobLockKeys.TryParseAddon(key, out var rank, out var addonId, out var name)
                && addonId == context.Id && contributions.Locks.Any(l => l.Name == name && l.Rank == rank);
        }
        catch (ArgumentException)
        {
            own = false;
        }
        if (!own)
            throw new ArgumentException($"'{key}' is no lock key of addon {context.Id}; build keys with the AddonLockKey from AddLock.", nameof(key));
    }
}

/// <summary>The values were read and validated at load (<see cref="AddonContributionValidator.ReadSettings"/>).</summary>
public sealed class AddonSettings(AddonContext context, AddonContributions contributions, IReadOnlyDictionary<string, object?> values) : IAddonSettings
{
    public T Get<T>(string name)
    {
        var setting = contributions.Settings.FirstOrDefault(s => s.Name == name)
            ?? throw new ArgumentException($"Setting '{name}' is not registered by addon {context.Id}.", nameof(name));
        if (setting.ValueType != typeof(T))
            throw new ArgumentException($"Setting '{name}' of addon {context.Id} is a {setting.ValueType.Name}, not a {typeof(T).Name}.", nameof(name));
        return (T)values[name]!;
    }
}

/// <summary>Clients from the host's pooled handlers, named <c>addon:&lt;addonId&gt;:&lt;name&gt;</c>.</summary>
public sealed class AddonHttpClients(AddonContext context, IHttpClientFactory factory) : IAddonHttpClients
{
    public HttpClient Create(string name)
    {
        if (!AddonNames.IsValidLocalName(name))
            throw new ArgumentException($"Client name '{name}' does not match {AddonNames.LocalNamePattern}.", nameof(name));
        return factory.CreateClient(NameOf(context.Id, name));
    }

    public static string NameOf(string addonId, string name) => "addon:" + addonId + ":" + name;
}
