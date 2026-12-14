namespace Snugshelf.Addons.Abstractions.Health;

/// <summary>An addon never makes the server unhealthy; at worst it shows as degraded.</summary>
public enum AddonHealthStatus
{
    Healthy,
    Degraded,
}

public sealed record AddonHealthResult(AddonHealthStatus Status, string? Message = null)
{
    public static AddonHealthResult Healthy(string? message = null) => new(AddonHealthStatus.Healthy, message);

    public static AddonHealthResult Degraded(string message) => new(AddonHealthStatus.Degraded, message);
}

/// <summary>
/// A readiness contribution (registered with <c>AddHealthCheck</c>). The host runs it with a 2 s timeout; an exception
/// or a timeout reports <see cref="AddonHealthStatus.Degraded"/>.
/// </summary>
public interface IAddonHealthCheck
{
    Task<AddonHealthResult> CheckAsync(CancellationToken cancellationToken);
}
