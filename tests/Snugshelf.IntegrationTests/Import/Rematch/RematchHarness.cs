using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Import.Runs;

namespace Snugshelf.IntegrationTests.Import.Rematch;

/// <summary>Hilfen für den Neuabgleich (Plan <c>m35-rematch</c>) als Erweiterungen von <see cref="ImportHarness"/>.</summary>
internal static class RematchHarness
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Meldet <c>ItemIdentityChanged</c> wie ein Refresh oder Fix-Match und wartet auf den nächsten <c>import-rematch</c>.</summary>
    public static async Task<Job> IdentityChangedAsync(this ImportHarness h, Guid libraryId, params Guid[] itemIds)
    {
        var before = await RematchJobsAsync(h);
        h.Host.Host.Services.GetRequiredService<IEventBus>().Publish(new ItemIdentityChanged(libraryId, itemIds));
        return await NextRematchAsync(h, before);
    }

    /// <summary>Stellt <c>import-rematch</c> direkt ein und wartet auf das Ende.</summary>
    public static async Task<Job> RematchAsync(this ImportHarness h, ImportRematchJobParameters parameters, JobState expected = JobState.Succeeded)
    {
        var scheduler = h.Host.Host.Services.GetRequiredService<IJobScheduler>();
        var job = await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.ImportRematch, null, null, parameters), Ct);
        return await h.Host.WaitForJobAsync(job.JobId, expected);
    }

    /// <summary>Wartet, bis ein weiterer <c>import-rematch</c> fertig ist (Erfolg oder Fehler).</summary>
    public static async Task<Job> NextRematchAsync(this ImportHarness h, int before)
    {
        var deadline = DateTime.UtcNow + Metadata.ItemHost.Wait;
        while (true)
        {
            await using var db = await h.Host.ContextAsync();
            var done = await db.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.ImportRematch && (j.State == JobState.Succeeded || j.State == JobState.Failed))
                .OrderBy(j => j.CreatedAt).ToListAsync(Ct);
            if (done.Count > before)
                return done[^1];
            Assert.True(DateTime.UtcNow < deadline, "No import-rematch finished.");
            await Task.Delay(20, Ct);
        }
    }

    public static async Task<int> RematchJobsAsync(this ImportHarness h)
    {
        await using var db = await h.Host.ContextAsync();
        return await db.Jobs.CountAsync(j => j.Kind == JobKinds.ImportRematch && (j.State == JobState.Succeeded || j.State == JobState.Failed), Ct);
    }

    public static async Task<ImportSourceItem> SourceItemAsync(this ImportHarness h, string key, Guid? sourceId = null)
    {
        await using var db = await h.Host.ContextAsync();
        var id = sourceId ?? h.SourceId;
        return await db.ImportSourceItems.AsNoTracking().SingleAsync(s => s.ImportSourceId == id && s.SourceItemKey == key, Ct);
    }

    public static async Task SetExternalIdAsync(this ImportHarness h, Guid itemId, string provider, string? value)
    {
        await using var db = await h.Host.ContextAsync();
        await db.ExternalIds.Where(e => e.ItemId == itemId && e.Provider == provider).ExecuteDeleteAsync(Ct);
        if (value is not null)
        {
            db.ExternalIds.Add(new ExternalId { ItemId = itemId, Provider = provider, Value = value });
            await db.SaveChangesAsync(Ct);
        }
    }

    /// <summary><c>PUT …/match</c>, gibt die Job-Id zurück.</summary>
    public static async Task<Guid> PutMatchAsync(this ImportHarness h, Guid sourceItemId, Guid? itemId, Guid? sourceId = null) =>
        (await h.Host.ReadAsync<RunHarness.JobAcceptedView>(
            await h.Host.SendAsync(HttpMethod.Put, $"/import/sources/{sourceId ?? h.SourceId}/items/{sourceItemId}/match", new { itemId }),
            HttpStatusCode.Accepted)).JobId;

    public static Dictionary<string, long> Result(this Job job) =>
        System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, long>>(job.Result ?? "{}")!;
}
