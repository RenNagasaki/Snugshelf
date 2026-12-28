namespace Snugshelf.Addons.Abstractions.Jobs;

/// <summary>
/// Short, repeatable work run once per interval (ADDONS.md 3 "Timers", registered with <c>AddTimer</c>; interval
/// 1 minute to 24 hours; the first run after one interval unless registered with another delay). Long or deleting work belongs in a job the timer enqueues (D54).
/// </summary>
public interface IAddonTimer
{
    Task RunAsync(CancellationToken cancellationToken);
}
