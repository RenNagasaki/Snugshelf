namespace Snugshelf.Server.Startup;

/// <summary>
/// Signal „Startschritte 1 bis 14 sind durch“ (ARCHITECTURE §9). Hosted Services, die die DB brauchen (Job-Scheduler,
/// Schritt 15), warten darauf. Ohne Startschritte (OpenAPI-Export beim Build) kommt es nie, sie bleiben dann untätig.
/// </summary>
public sealed class StartupCompletion
{
    private readonly TaskCompletionSource _completed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Completed => _completed.Task;

    public void MarkCompleted() => _completed.TrySetResult();
}
