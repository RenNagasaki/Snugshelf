using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Snugshelf.Addons.Abstractions.Jobs;

/// <summary>The running job as the handler sees it.</summary>
public interface IAddonJobContext
{
    Guid JobId { get; }

    /// <summary>The parameters given to <see cref="IAddonJobScheduler.EnqueueAsync"/>; an empty object without any.</summary>
    JsonElement Parameters { get; }

    /// <summary>Progress shown to admins; <paramref name="done"/> of <paramref name="total"/> units.</summary>
    void ReportProgress(int done, int total);

    /// <summary>The job's result object (<c>Job.Result</c>); a later call replaces an earlier one.</summary>
    void SetResult(JsonObject result);

    /// <summary>Ends the job as failed with the local <paramref name="code"/>; the host prefixes it with the addon id.</summary>
    [DoesNotReturn]
    void Fail(string code) => throw new AddonJobFailedException(code);
}
