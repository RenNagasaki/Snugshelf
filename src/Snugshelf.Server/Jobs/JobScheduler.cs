using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Jobs;

/// <summary>
/// Startet etwas beim Start des Schedulers (Startschritt 15), bevor er die <c>Queued</c>-Jobs einliest, z. B.
/// <c>library-delete</c> für Bibliotheken mit <c>DeletingAt</c> neu einstellen (D53). Je Fachplan eine Implementierung.
/// </summary>
public interface IJobStartupRecovery
{
    Task RecoverAsync(IJobScheduler scheduler, CancellationToken cancellationToken);
}

/// <summary>
/// Eigener Job-Scheduler (ARCHITECTURE §2, D54): Job-Tabelle + Channel. <see cref="EnqueueAsync"/> schreibt sofort
/// <c>Queued</c>, ausgeführt wird in der Reihenfolge der Anlage mit höchstens <see cref="MaxParallel"/> Jobs zugleich.
/// Gegenseitigen Ausschluss regeln die Handler über den Lock-Katalog, nicht der Scheduler. Startschritt 15: erst
/// <see cref="IJobStartupRecovery"/>, dann alle <c>Queued</c> nach <c>CreatedAt</c>, <c>WaitingForApproval</c> nie.
/// Beim Herunterfahren bekommen laufende Jobs das CancellationToken und enden mit <c>Interrupted</c>.
/// </summary>
public sealed partial class JobScheduler : BackgroundService, IJobScheduler
{
    /// <summary>Feste Obergrenze paralleler Jobs (D62). Locks trennen, was sich ausschließt, die Grenze schont nur CPU und Platten.</summary>
    public const int MaxParallel = 4;

    internal static readonly TimeSpan EventInterval = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan PersistInterval = TimeSpan.FromSeconds(5);

    private readonly IServiceProvider _services;
    private readonly Lazy<IReadOnlyDictionary<string, IJobHandler>> _handlers;
    private readonly StartupCompletion _startup;
    private readonly IEventBus _events;
    private readonly TimeProvider _time;
    private readonly ILogger<JobScheduler> _logger;
    private readonly Channel<Guid> _queue = System.Threading.Channels.Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });
    private readonly SemaphoreSlim _enqueueLock = new(1, 1);
    private bool _accepting;
    private readonly TaskCompletionSource _acceptingSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes after the start read of the queued rows; a row written later reaches the queue only through an enqueue.</summary>
    internal Task Accepting => _acceptingSignal.Task;

    // Je Ziel einer Art aus MergeWhileQueued läuft höchstens ein Job, weitere bleiben Queued (dort wird zusammengeführt)
    // und kommen erst nach dessen Ende in die Queue. Sonst belegten sie Slots, nur um auf den Lock des Handlers zu warten.
    private readonly Lock _targetGate = new();
    private readonly HashSet<string> _busyTargets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Queue<Guid>> _deferred = new(StringComparer.Ordinal);

    /// <summary>
    /// DB, Handler und Wiederaufnahmen werden erst beim Gebrauch aufgelöst: Der OpenAPI-Export baut den Host ohne
    /// gültige Einstellungen und ohne DB (CLAUDE.md „OpenAPI“).
    /// </summary>
    public JobScheduler(IServiceProvider services, StartupCompletion startup, IEventBus events, TimeProvider time, ILogger<JobScheduler> logger)
    {
        _services = services;
        _startup = startup;
        _events = events;
        _time = time;
        _logger = logger;
        _handlers = new Lazy<IReadOnlyDictionary<string, IJobHandler>>(() => IndexHandlers(services.GetServices<IJobHandler>()));
    }

    private IDbContextFactory<SnugshelfDbContext> Contexts => _services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();

    // Resolved per call: the addon loader fills the catalog in start step 8a, after the scheduler exists.
    private IJobKindCatalog Kinds => _services.GetRequiredService<IJobKindCatalog>();

    private IJobHandler? Handler(string kind) =>
        _handlers.Value.TryGetValue(kind, out var handler) ? handler : Kinds.AddonHandler(kind);

    internal static IReadOnlyDictionary<string, IJobHandler> IndexHandlers(IEnumerable<IJobHandler> handlers)
    {
        var byKind = new Dictionary<string, IJobHandler>(StringComparer.Ordinal);
        foreach (var handler in handlers)
        {
            if (!JobKinds.All.Contains(handler.Kind))
                throw new InvalidOperationException($"Job handler for unknown kind '{handler.Kind}', add it to JobKinds.");
            // Wie bei DI üblich gewinnt die zuletzt registrierte: Tests ersetzen so den Handler eines Moduls.
            byKind[handler.Kind] = handler;
        }
        return byKind;
    }

    /// <summary>Gibt es für die Art einen Handler? <c>POST /jobs</c> antwortet sonst mit 409.</summary>
    public bool CanRun(string kind) => Handler(kind) is not null;

    public async Task<JobEnqueueResult> EnqueueAsync(JobRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Kinds.IsKnown(request.Kind))
            throw new ArgumentException($"Unknown job kind '{request.Kind}'.", nameof(request));
        using (JsonDocument.Parse(request.Parameters))
        {
            // Nur prüfen: Parameters muss gültiges JSON sein, sonst scheitert die Wiederaufnahme.
        }

        await _enqueueLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        Job job;
        try
        {
            await using var db = await Contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            if (JobKinds.OnePerTarget.Contains(request.Kind))
            {
                var existing = await db.Jobs.AsNoTracking()
                    .Where(j => j.Kind == request.Kind && j.TargetType == request.TargetType && j.TargetId == request.TargetId
                        && (j.State == JobState.Queued || j.State == JobState.WaitingForApproval || j.State == JobState.Running))
                    .Select(j => (Guid?)j.Id).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
                if (existing is { } id)
                    return new JobEnqueueResult(id, Created: false);
            }
            else if (JobKinds.MergeWhileQueued.TryGetValue(request.Kind, out var merge))
            {
                var queued = await db.Jobs.AsNoTracking()
                    .Where(j => j.Kind == request.Kind && j.TargetType == request.TargetType && j.TargetId == request.TargetId && j.State == JobState.Queued)
                    .Select(j => new { j.Id, j.Parameters }).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
                // Nur solange er noch wartet: Hat RunAsync ihn inzwischen gestartet, trifft das Update nichts, dann ein neuer Job.
                if (queued is not null && await db.Jobs.Where(j => j.Id == queued.Id && j.State == JobState.Queued)
                        .ExecuteUpdateAsync(u => u.SetProperty(j => j.Parameters, merge(queued.Parameters, request.Parameters)), cancellationToken)
                        .ConfigureAwait(false) == 1)
                    return new JobEnqueueResult(queued.Id, Created: false);
            }

            job = new Job
            {
                Kind = request.Kind,
                State = JobState.Queued,
                TargetType = request.TargetType,
                TargetId = request.TargetId,
                Parameters = request.Parameters,
                CreatedAt = _time.GetUtcNow(),
            };
            db.Jobs.Add(job);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            // Vor dem Start liest ExecuteAsync die Zeile selbst ein, danach geht sie direkt in die Queue.
            if (_accepting)
                _queue.Writer.TryWrite(job.Id);
        }
        finally
        {
            _enqueueLock.Release();
        }

        LogEnqueued(_logger, job.Kind, job.Id);
        _events.Publish(new JobChanged(JobView.From(job)));
        return new JobEnqueueResult(job.Id, Created: true);
    }

    public async Task<bool> ReleaseWaitingAsync(Guid jobId, string? parameters, CancellationToken cancellationToken)
    {
        if (parameters is not null)
        {
            using (JsonDocument.Parse(parameters))
            {
                // Nur prüfen, wie in EnqueueAsync.
            }
        }

        await _enqueueLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        Job job;
        try
        {
            await using var db = await Contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var waiting = db.Jobs.Where(j => j.Id == jobId && j.State == JobState.WaitingForApproval);
            var updated = parameters is null
                ? await waiting.ExecuteUpdateAsync(u => u.SetProperty(j => j.State, JobState.Queued), cancellationToken).ConfigureAwait(false)
                : await waiting.ExecuteUpdateAsync(u => u.SetProperty(j => j.State, JobState.Queued).SetProperty(j => j.Parameters, parameters), cancellationToken)
                    .ConfigureAwait(false);
            if (updated == 0)
                return false;
            job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId, cancellationToken).ConfigureAwait(false);
            // Vor dem Start liest ExecuteAsync die Zeile selbst ein (Queued), danach geht sie direkt in die Queue.
            if (_accepting)
                _queue.Writer.TryWrite(job.Id);
        }
        finally
        {
            _enqueueLock.Release();
        }

        LogEnqueued(_logger, job.Kind, job.Id);
        _events.Publish(new JobChanged(JobView.From(job)));
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _startup.Completed.WaitAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        _ = _handlers.Value;
        foreach (var recovery in _services.GetServices<IJobStartupRecovery>())
            await recovery.RecoverAsync(this, stoppingToken).ConfigureAwait(false);
        foreach (var recovery in _services.GetServices<IModuleJobRecovery>())
            await recovery.RecoverAsync(this, stoppingToken).ConfigureAwait(false);

        await _enqueueLock.WaitAsync(stoppingToken).ConfigureAwait(false);
        try
        {
            await using var db = await Contexts.CreateDbContextAsync(stoppingToken).ConfigureAwait(false);
            var queued = await db.Jobs.AsNoTracking().Where(j => j.State == JobState.Queued)
                .OrderBy(j => j.CreatedAt).ThenBy(j => j.Id).Select(j => j.Id).ToListAsync(stoppingToken).ConfigureAwait(false);
            foreach (var id in queued)
                _queue.Writer.TryWrite(id);
            _accepting = true;
            _acceptingSignal.TrySetResult();
        }
        finally
        {
            _enqueueLock.Release();
        }

        using var slots = new SemaphoreSlim(MaxParallel, MaxParallel);
        var running = new List<Task>();
        try
        {
            await foreach (var id in _queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                await slots.WaitAsync(stoppingToken).ConfigureAwait(false);
                running.RemoveAll(t => t.IsCompleted);
                running.Add(RunSlotAsync(id, slots, stoppingToken));
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Herunterfahren: laufende Jobs enden mit Interrupted, unten abwarten.
        }
        await Task.WhenAll(running).ConfigureAwait(false);
    }

    private async Task RunSlotAsync(Guid id, SemaphoreSlim slots, CancellationToken stoppingToken)
    {
        try
        {
            await Task.Yield();
            await RunAsync(id, stoppingToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Ein Fehler im Scheduler selbst darf die übrigen Jobs nicht mitreißen.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogSchedulerError(_logger, e, id);
        }
        finally
        {
            slots.Release();
        }
    }

    private static string? SerialKey(Job job) =>
        JobKinds.RunExclusive.Contains(job.Kind) ? job.Kind
        : JobKinds.MergeWhileQueued.ContainsKey(job.Kind) ? $"{job.Kind}|{job.TargetType}|{job.TargetId}" : null;

    /// <summary>Belegt das Ziel oder stellt den Job zurück. <c>false</c> = zurückgestellt.</summary>
    private bool TryEnterTarget(string key, Guid id)
    {
        lock (_targetGate)
        {
            if (_busyTargets.Add(key))
                return true;
            if (!_deferred.TryGetValue(key, out var waiting))
                _deferred[key] = waiting = new Queue<Guid>();
            waiting.Enqueue(id);
            return false;
        }
    }

    private void LeaveTarget(string key)
    {
        lock (_targetGate)
        {
            _busyTargets.Remove(key);
            if (_deferred.TryGetValue(key, out var waiting))
            {
                while (waiting.TryDequeue(out var next))
                    _queue.Writer.TryWrite(next);
                _deferred.Remove(key);
            }
        }
    }

    private async Task RunAsync(Guid id, CancellationToken stoppingToken)
    {
        string? serialKey;
        await using (var db = await Contexts.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false))
        {
            var queued = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == id, CancellationToken.None).ConfigureAwait(false);
            if (queued.State != JobState.Queued)
                return;
            serialKey = SerialKey(queued);
        }
        if (serialKey is not null && !TryEnterTarget(serialKey, id))
            return;
        try
        {
            await RunStartedAsync(id, stoppingToken).ConfigureAwait(false);
        }
        finally
        {
            if (serialKey is not null)
                LeaveTarget(serialKey);
        }
    }

    private async Task RunStartedAsync(Guid id, CancellationToken stoppingToken)
    {
        // A slot that gets free because of the shutdown starts nothing: the job stays Queued and runs after the restart.
        if (stoppingToken.IsCancellationRequested)
            return;
        Job job;
        await using (var db = await Contexts.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false))
        {
            // Bedingter Übergang: Zwischen Anlage und Start kann der Nachlauf eines Restores den Job auf Interrupted
            // gesetzt haben, und ein zusammengeführter Auftrag ändert Parameters nur, solange er Queued ist.
            var startedAt = SnugshelfDbContext.TruncateToMicroseconds(_time.GetUtcNow());
            var started = await db.Jobs.Where(j => j.Id == id && j.State == JobState.Queued)
                .ExecuteUpdateAsync(u => u.SetProperty(j => j.State, JobState.Running).SetProperty(j => j.StartedAt, startedAt), CancellationToken.None)
                .ConfigureAwait(false);
            if (started == 0)
                return;
            job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == id, CancellationToken.None).ConfigureAwait(false);
        }
        _events.Publish(new JobChanged(JobView.From(job)));

        var context = new JobContext(this, job);
        JobState final;
        string? error = null;
        try
        {
            if (Handler(job.Kind) is not { } handler)
                throw new JobFailedException(JobErrors.NoHandler, $"No handler for job kind '{job.Kind}'.");
            LogStarted(_logger, job.Kind, job.Id);
            await handler.RunAsync(context, stoppingToken).ConfigureAwait(false);
            final = JobState.Succeeded;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            final = JobState.Interrupted;
            error = JobErrors.Shutdown;
        }
        catch (JobFailedException e)
        {
            final = JobState.Failed;
            error = e.Code;
            LogFailed(_logger, e, job.Kind, job.Id, e.Code);
        }
#pragma warning disable CA1031 // Jeder Fehler eines Handlers beendet nur diesen Job.
        catch (Exception e)
#pragma warning restore CA1031
        {
            final = JobState.Failed;
            error = JobErrors.Unexpected;
            LogFailed(_logger, e, job.Kind, job.Id, e.Message);
        }

        await context.FlushAsync().ConfigureAwait(false);
        var finishedAt = _time.GetUtcNow();
        await using (var db = await Contexts.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false))
        {
            var row = await db.Jobs.SingleAsync(j => j.Id == id, CancellationToken.None).ConfigureAwait(false);
            // Der Nachlauf eines Restores kann einen Job schon auf Interrupted gesetzt haben, das bleibt so. Ein Handler, der
            // seine eigene Zeile auf WaitingForApproval gesetzt hat (angehaltener cleanup-run, Review H-6), bleibt wartend:
            // FinishedAt nur bei Endzuständen, damit JobView ihn nicht als beendet zeigt.
            if (row.State == JobState.Running)
            {
                row.State = final;
                row.Error = Truncate(error);
            }
            row.Result = context.Result;
            row.Progress = row.State == JobState.Succeeded ? 1d : context.Progress;
            row.FinishedAt = row.State is JobState.Succeeded or JobState.Failed or JobState.Interrupted ? finishedAt : null;
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            job = row;
        }
        LogFinished(_logger, job.Kind, job.Id, job.State);
        _events.Publish(new JobChanged(JobView.From(job)));
    }

    private static string? Truncate(string? error) =>
        error is { Length: > Job.MaxErrorLength } ? error[..Job.MaxErrorLength] : error;

    private async Task PersistProgressAsync(Guid id, double progress)
    {
        try
        {
            await using var db = await Contexts.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false);
            await db.Jobs.Where(j => j.Id == id && j.State == JobState.Running)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.Progress, progress), CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Fortschritt ist Komfort, ein Fehler beim Schreiben bricht den Job nicht ab.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogProgressFailed(_logger, e, id);
        }
    }

    /// <summary>Fortschritt gedrosselt: SSE höchstens je <see cref="EventInterval"/>, DB je <see cref="PersistInterval"/>.</summary>
    private sealed class JobContext(JobScheduler scheduler, Job job) : IJobContext
    {
        private readonly Lock _gate = new();
        private DateTimeOffset _lastEvent = DateTimeOffset.MinValue;
        private DateTimeOffset _lastPersist = scheduler._time.GetUtcNow();
        private Task _persisting = Task.CompletedTask;

        public Guid JobId => job.Id;

        public string? TargetType => job.TargetType;

        public Guid? TargetId => job.TargetId;

        public string Parameters => job.Parameters;

        public double? Progress { get; private set; }

        public string? Result { get; private set; }

        public TParameters ReadParameters<TParameters>() =>
            JsonSerializer.Deserialize<TParameters>(job.Parameters, JobJson.Options)
            ?? throw new JobFailedException(JobErrors.InvalidParameters);

        public void ReportProgress(double progress)
        {
            var value = Math.Clamp(progress, 0d, 1d);
            var now = scheduler._time.GetUtcNow();
            bool publish;
            lock (_gate)
            {
                Progress = value;
                publish = now - _lastEvent >= EventInterval;
                if (publish)
                    _lastEvent = now;
                if (now - _lastPersist >= PersistInterval && _persisting.IsCompleted)
                {
                    _lastPersist = now;
                    _persisting = scheduler.PersistProgressAsync(job.Id, value);
                }
            }
            if (publish)
                scheduler._events.Publish(new JobChanged(JobView.From(job) with { Progress = value }));
        }

        public void SetResult(IReadOnlyDictionary<string, long> counters)
        {
            var json = JobResults.Write(counters);
            lock (_gate)
                Result = json;
        }

        public Task FlushAsync()
        {
            lock (_gate)
                return _persisting;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Job {Kind} {JobId} queued")]
    private static partial void LogEnqueued(ILogger logger, string kind, Guid jobId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Job {Kind} {JobId} started")]
    private static partial void LogStarted(ILogger logger, string kind, Guid jobId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Job {Kind} {JobId} finished: {State}")]
    private static partial void LogFinished(ILogger logger, string kind, Guid jobId, JobState state);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {Kind} {JobId} failed: {Reason}")]
    private static partial void LogFailed(ILogger logger, Exception exception, string kind, Guid jobId, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not store progress of job {JobId}")]
    private static partial void LogProgressFailed(ILogger logger, Exception exception, Guid jobId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Job scheduler failed to run job {JobId}")]
    private static partial void LogSchedulerError(ILogger logger, Exception exception, Guid jobId);
}

/// <summary>Codes in <see cref="Job.Error"/>, die der Scheduler selbst setzt.</summary>
public static class JobErrors
{
    public const string NoHandler = "jobs.no_handler";
    public const string Unexpected = "jobs.unexpected_error";
    public const string Shutdown = "jobs.shutdown";
    public const string Restarted = "jobs.restarted";
    public const string InvalidParameters = "jobs.invalid_parameters";

    /// <summary>Vom Nachlauf eines Restores auf <c>Interrupted</c> gesetzt (D52), der Start stellt solche Jobs nie neu ein.</summary>
    public const string DbRestored = "db.restored";
}
