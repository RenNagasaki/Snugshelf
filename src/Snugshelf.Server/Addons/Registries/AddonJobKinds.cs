using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Core.Data;
using Snugshelf.Core.Jobs;
using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>Job kinds of this host instance: the core kinds plus <c>&lt;addonId&gt;:&lt;name&gt;</c> of the loaded addons.</summary>
public sealed class AddonJobKindCatalog(AddonRegistry registry) : IJobKindCatalog
{
    public bool IsKnown(string kind) => CoreJobKindCatalog.Instance.IsKnown(kind) || AddonHandler(kind) is not null;

    public IJobHandler? AddonHandler(string kind)
    {
        if (kind is null || AddonKeys.Split(kind) is not var (addonId, name) || registry.Find(addonId) is not { } addon)
            return null;
        return addon.Contributions.Jobs.FirstOrDefault(j => j.Name == name) is { } job ? new AddonJobHandler(addon, job) : null;
    }
}

/// <summary>Addon lock names and ranks of this host instance, for <c>InProcessJobLock</c>.</summary>
public sealed class AddonLockCatalog(AddonRegistry registry) : IAddonLockCatalog
{
    public bool IsRegistered(string addonId, string name, int rank) =>
        registry.Find(addonId) is { } addon && addon.Contributions.Locks.Any(l => l.Name == name && l.Rank == rank);
}

/// <summary>Splits namespaced keys <c>&lt;addonId&gt;:&lt;name&gt;</c>.</summary>
public static class AddonKeys
{
    public static (string AddonId, string Name)? Split(string key)
    {
        var colon = key.IndexOf(':', StringComparison.Ordinal);
        return colon <= 0 || colon == key.Length - 1 ? null : (key[..colon], key[(colon + 1)..]);
    }
}

/// <summary>Runs one addon job kind: the handler from the addon's services in a scope per run (ADDONS.md 3 "Jobs").</summary>
public sealed class AddonJobHandler(LoadedAddon addon, AddonJobRegistration job) : IJobHandler
{
    public string Kind => addon.Prefixed(job.Name);

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await using var scope = addon.Services.CreateAsyncScope();
        var handler = (IAddonJobHandler)scope.ServiceProvider.GetRequiredService(job.HandlerType);
        try
        {
            await handler.RunAsync(new AddonJobContext(context), cancellationToken).ConfigureAwait(false);
        }
        catch (AddonJobFailedException e)
        {
            throw new JobFailedException(addon.Id + "." + e.Code, $"Addon {addon.Id} job {job.Name} failed: {e.Message}");
        }
    }

    private sealed class AddonJobContext(IJobContext context) : IAddonJobContext
    {
        public Guid JobId => context.JobId;

        public JsonElement Parameters { get; } = Parse(context.Parameters);

        public void ReportProgress(int done, int total) => context.ReportProgress(total <= 0 ? 0d : (double)done / total);

        /// <summary><c>Job.Result</c> holds counters only (D65): every value must be an integer.</summary>
        public void SetResult(JsonObject result)
        {
            ArgumentNullException.ThrowIfNull(result);
            var counters = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var (key, value) in result)
            {
                if (value is not JsonValue number || number.GetValueKind() != JsonValueKind.Number
                    || !long.TryParse(number.ToJsonString(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var count))
                    throw new ArgumentException($"Job result '{key}' is not an integer; Job.Result holds counters only.", nameof(result));
                counters[key] = count;
            }
            context.SetResult(counters);
        }

        private static JsonElement Parse(string json)
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            return document.RootElement.Clone();
        }
    }
}
