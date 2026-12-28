using System.Collections.Concurrent;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notices;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// The failure wrapper of work package scope item 4 for addon code outside core transactions (event subscriptions,
/// client event rules, timers, start-up and housekeeping steps): catches, logs with the addon id and raises at most one
/// notice <c>addon.handler_failed</c> per addon and hour. A throwing rule counts as <c>false</c>.
/// </summary>
public sealed partial class AddonFailureGuard(IServiceProvider services, TimeProvider time, ILogger<AddonFailureGuard> logger)
{
    public static readonly TimeSpan NoticeInterval = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastNotice = new(StringComparer.Ordinal);

    /// <summary>Runs <paramref name="action"/>; <c>false</c> when it threw (reported). Cancellation of <paramref name="cancellationToken"/> passes.</summary>
    public async Task<bool> RunAsync(string addonId, string what, Func<Task> action, CancellationToken cancellationToken)
    {
        if (await FailureOfAsync(action, cancellationToken).ConfigureAwait(false) is not { } failure)
            return true;
        Report(addonId, what, failure);
        return false;
    }

    /// <summary>
    /// <see cref="RunAsync"/> for addon code inside an open core transaction: the failure is logged at once, its notice is
    /// raised by the result, which the caller releases after its commit (on SQLite an earlier notice waits for that very
    /// transaction until it times out). <c>null</c> when <paramref name="action"/> succeeded.
    /// </summary>
    public async Task<IAfterCommit?> RunInTransactionAsync(string addonId, string what, Func<Task> action, CancellationToken cancellationToken)
    {
        if (await FailureOfAsync(action, cancellationToken).ConfigureAwait(false) is not { } failure)
            return null;
        LogFailed(logger, failure, addonId, what);
        return new AfterCommit(() => Notify(addonId, what, failure));
    }

    private static async Task<Exception?> FailureOfAsync(Func<Task> action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        try
        {
            await action().ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Addon code never stops the core or other addons.
        catch (Exception e)
#pragma warning restore CA1031
        {
            return e;
        }
    }

    /// <summary>Evaluates a visibility rule; a throwing rule counts as <c>false</c>.</summary>
    public bool Evaluate(string addonId, string what, Func<bool> rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        try
        {
            return rule();
        }
#pragma warning disable CA1031 // A rule that throws hides the event, it never breaks the event stream.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Report(addonId, what, e);
            return false;
        }
    }

    /// <summary>
    /// Runs synchronous addon code (library type members); a throw is reported and answered with
    /// <paramref name="fallback"/> of the exception.
    /// </summary>
    public T Run<T>(string addonId, string what, Func<T> action, Func<Exception, T> fallback)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(fallback);
        try
        {
            return action();
        }
#pragma warning disable CA1031 // Addon code outside a core transaction never stops the core or other addons.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Report(addonId, what, e);
            return fallback(e);
        }
    }

    /// <summary>Not while the caller holds an open transaction; there <see cref="RunInTransactionAsync"/> defers the notice.</summary>
    public void Report(string addonId, string what, Exception exception)
    {
        LogFailed(logger, exception, addonId, what);
        Notify(addonId, what, exception);
    }

    private void Notify(string addonId, string what, Exception exception)
    {
        var now = time.GetUtcNow();
        var due = false;
        _lastNotice.AddOrUpdate(addonId, _ =>
        {
            due = true;
            return now;
        }, (_, last) =>
        {
            due = now - last >= NoticeInterval;
            return due ? now : last;
        });
        if (due)
            _ = RaiseAsync(addonId, what, exception);
    }

    private async Task RaiseAsync(string addonId, string what, Exception exception)
    {
        try
        {
            var message = $"Addon {addonId} failed in {what}: {exception.GetType().Name}: {exception.Message}";
            await services.GetRequiredService<IAdminNotices>().RaiseAsync(AdminNoticeSeverity.Warning, AddonErrors.HandlerFailed, addonId,
                AddonNoticeText.Truncate(message), CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The notice is a courtesy; a host that is stopping may not write it any more.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogNoticeFailed(logger, e, addonId);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Addon {AddonId} failed in {What}")]
    private static partial void LogFailed(ILogger logger, Exception exception, string addonId, string what);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not raise the failure notice of addon {AddonId}")]
    private static partial void LogNoticeFailed(ILogger logger, Exception exception, string addonId);
}

/// <summary>Notice messages of the addon host fit <c>AdminNotice.Message</c>.</summary>
public static class AddonNoticeText
{
    public const int MaxLength = 4000;

    public static string Truncate(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return message.Length <= MaxLength ? message : message[..MaxLength];
    }
}
