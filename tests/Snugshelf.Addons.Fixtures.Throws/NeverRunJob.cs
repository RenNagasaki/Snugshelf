using Snugshelf.Addons.Abstractions.Jobs;

namespace Snugshelf.Addons.Fixtures.Throws;

internal sealed class NeverRunJob : IAddonJobHandler
{
    public Task RunAsync(IAddonJobContext context, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("A job of a refused addon must never run.");
}
