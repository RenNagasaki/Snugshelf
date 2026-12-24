namespace Snugshelf.Server.Addons.Install;

/// <summary>
/// The start work of ADDONS.md 4.2 step 8a before the loader reads the rows (staging cleanup, removals, stale version
/// folders, volume packages). The loader calls it as its first statement.
/// </summary>
public interface IAddonPreLoad
{
    Task RunAsync(CancellationToken cancellationToken);
}

/// <summary>Default until the start steps are registered: does nothing.</summary>
public sealed class NoAddonPreLoad : IAddonPreLoad
{
    public Task RunAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
