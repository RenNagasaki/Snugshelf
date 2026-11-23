using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Server.Jobs.Housekeeping;

/// <summary>
/// Job <c>housekeeping</c> (D57, D63, D65): alle Aufbewahrungsfristen an einer Stelle. Ruft die
/// <see cref="IHousekeepingStep"/>s nach <see cref="IHousekeepingStep.Order"/> (dann <see cref="IHousekeepingStep.Name"/>),
/// je Aufruf eine Transaktion, erneut solange <see cref="HousekeepingStepResult.More"/>, und deren
/// <see cref="HousekeepingStepResult.AfterCommit"/> nach jedem Commit. Zähler je Schritt unter seinem <c>Name</c> in
/// <c>Job.Result</c>, dazu <c>&lt;name&gt;-skipped</c> (Lock belegt, D66 Punkt 2) bzw. <c>&lt;name&gt;-failed</c>, und
/// dieselben Zähler als eine Log-Zeile je Lauf. Ein scheiternder Schritt bricht nur seine Batches ab, die übrigen laufen,
/// danach endet der Job <c>Failed</c> mit <see cref="StepFailedCode"/>. Ob er in einer Nacht läuft, entscheidet die Kette
/// (<c>Nightly/NightlyChain</c>).
/// </summary>
public sealed partial class HousekeepingJobHandler(
    IEnumerable<IHousekeepingStep> steps,
    IDbContextFactory<SnugshelfDbContext> contexts,
    TimeProvider time,
    ISessionRegistry sessions,
    ILogger<HousekeepingJobHandler> logger) : IJobHandler
{
    public const string StepFailedCode = "housekeeping.step_failed";

    public const string SkippedSuffix = "-skipped";
    public const string FailedSuffix = "-failed";

    private readonly IReadOnlyList<IHousekeepingStep> _steps = Ordered(steps);

    public string Kind => JobKinds.Housekeeping;

    internal static IReadOnlyList<IHousekeepingStep> Ordered(IEnumerable<IHousekeepingStep> steps)
    {
        var list = steps.OrderBy(s => s.Order).ThenBy(s => s.Name, StringComparer.Ordinal).ToList();
        var duplicate = list.GroupBy(s => s.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new InvalidOperationException($"Housekeeping step name '{duplicate.Key}' is registered twice.");
        return list;
    }

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var run = new HousekeepingContext(time.GetUtcNow());
        var counters = new SortedDictionary<string, long>(StringComparer.Ordinal);
        var failed = new List<string>();
        for (var i = 0; i < _steps.Count; i++)
        {
            var step = _steps[i];
            counters[step.Name] = 0;
            try
            {
                bool more;
                do
                {
                    var result = await RunOnceAsync(step, run, cancellationToken).ConfigureAwait(false);
                    counters[step.Name] += result.Deleted;
                    more = result.More;
                }
                while (more);
            }
            catch (HousekeepingStepSkippedException e)
            {
                counters[step.Name + SkippedSuffix] = 1;
                LogSkipped(logger, step.Name, e.Message);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                context.SetResult(counters);
                throw;
            }
#pragma warning disable CA1031 // Ein scheiternder Schritt bricht nur seine Batches ab, die übrigen Schritte laufen.
            catch (Exception e)
#pragma warning restore CA1031
            {
                counters[step.Name + FailedSuffix] = 1;
                failed.Add(step.Name);
                LogStepFailed(logger, e, step.Name);
            }
            context.SetResult(counters);
            context.ReportProgress((i + 1d) / _steps.Count);
        }

        LogFinished(logger, string.Join(", ", counters.Select(c => $"{c.Key}={c.Value}")));
        if (failed.Count > 0)
            throw new JobFailedException(StepFailedCode, $"Housekeeping steps failed: {string.Join(", ", failed)}.");
    }

    private async Task<HousekeepingStepResult> RunOnceAsync(IHousekeepingStep step, HousekeepingContext run, CancellationToken cancellationToken)
    {
        HousekeepingStepResult result;
        IReadOnlyList<SessionEnding> endings;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            result = await step.RunAsync(db, run, cancellationToken).ConfigureAwait(false);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            endings = db.SessionEndings.Drain();
        }
        sessions.ApplyEnded(endings);
        result.AfterCommit?.Committed();
        return result;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Housekeeping finished: {Counters}")]
    private static partial void LogFinished(ILogger logger, string counters);

    [LoggerMessage(Level = LogLevel.Information, Message = "Housekeeping step {Step} skipped tonight: {Reason}")]
    private static partial void LogSkipped(ILogger logger, string step, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Housekeeping step {Step} failed, the other steps continue")]
    private static partial void LogStepFailed(ILogger logger, Exception exception, string step);
}
