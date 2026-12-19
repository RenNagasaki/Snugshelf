using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Events;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Addons.Abstractions.Settings;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Security;
using Snugshelf.Data.Addons;

namespace Snugshelf.Server.Addons.Hosting;

// The host services of the contract (IAddonBuilder documentation), one instance per addon in its own service provider.
// Each refuses names the addon did not register, so an addon cannot reach another addon's or a core contribution.

public sealed class AddonJobScheduler(AddonContext context, AddonContributions contributions, IJobScheduler scheduler) : IAddonJobScheduler
{
    public async Task<Guid> EnqueueAsync(string name, JsonObject? parameters = null, CancellationToken cancellationToken = default)
    {
        if (!contributions.Jobs.Any(j => j.Name == name))
            throw new ArgumentException($"Job '{name}' is not registered by addon {context.Id}.", nameof(name));
        var request = new JobRequest(context.Id + ":" + name, Parameters: parameters?.ToJsonString() ?? "{}");
        return (await scheduler.EnqueueAsync(request, cancellationToken).ConfigureAwait(false)).JobId;
    }
}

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

public sealed class AddonClientEvents(AddonContext context, AddonContributions contributions, IEventBus bus,
    IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json) : IAddonClientEvents
{
    public void Publish(string name, object payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (!contributions.ClientEvents.Any(e => e.Name == name))
            throw new ArgumentException($"Client event '{name}' is not registered by addon {context.Id}.", nameof(name));
        var element = JsonSerializer.SerializeToElement(payload, payload.GetType(), json.Value.SerializerOptions);
        bus.Publish(new AddonClientEvent(context.Id + ":" + name, element));
    }
}

public sealed class AddonAudit(AddonContext context, AddonContributions contributions, ISecurityAudit audit) : IAddonAudit
{
    public Task WriteAsync(string name, JsonObject? detail = null, Guid? userId = null, Guid? actorId = null, CancellationToken cancellationToken = default)
    {
        if (!contributions.AuditKinds.Contains(name, StringComparer.Ordinal))
            throw new ArgumentException($"Audit kind '{name}' is not registered by addon {context.Id}.", nameof(name));
        var kind = SecurityAuditKind.From(context.Id + ":" + name);
        return audit.WriteAsync(new SecurityAuditEntry(kind, detail ?? new JsonObject(), userId, actorId), cancellationToken);
    }
}

public sealed class AddonNotices(AddonContext context, IAdminNotices notices) : IAddonNotices
{
    public Task RaiseAsync(string code, JsonObject? detail = null, CancellationToken cancellationToken = default)
    {
        if (!AddonNames.IsValidLocalName(code))
            throw new ArgumentException($"Notice code '{code}' does not match {AddonNames.LocalNamePattern}.", nameof(code));
        return notices.RaiseAsync(AdminNoticeSeverity.Warning, context.Id + "." + code, context.Id,
            AddonNoticeText.Truncate(detail?.ToJsonString() ?? string.Empty), cancellationToken);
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

/// <summary>Secrets under the Data Protection purpose <c>addon-secret:&lt;addonId&gt;</c>, so no addon can read another's.</summary>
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

    private static string Checked(string name) =>
        AddonNames.IsValidLocalName(name) ? name : throw new ArgumentException($"Secret name '{name}' does not match {AddonNames.LocalNamePattern}.", nameof(name));
}

/// <summary>Clients from the host's pooled handlers, named <c>addon:&lt;addonId&gt;:&lt;name&gt;</c>.</summary>
public sealed class AddonHttpClients(AddonContext context, IHttpClientFactory factory) : IAddonHttpClients
{
    public HttpClient Create(string name)
    {
        if (!AddonNames.IsValidLocalName(name))
            throw new ArgumentException($"Client name '{name}' does not match {AddonNames.LocalNamePattern}.", nameof(name));
        return factory.CreateClient("addon:" + context.Id + ":" + name);
    }
}
