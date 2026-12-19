namespace Snugshelf.Addons.Abstractions.Http;

/// <summary>The host's authorization policies an addon endpoint can require; an addon cannot define its own.</summary>
public enum AddonEndpointPolicy
{
    /// <summary>Any signed-in principal, API keys included.</summary>
    Api,

    /// <summary>Admins only (also limited to the admin networks).</summary>
    Admin,

    /// <summary>Signed-in users, but not API keys (account management).</summary>
    Interactive,
}

/// <summary>The host's named rate limiters an addon endpoint can use (limits from <c>Http:RateLimits</c>).</summary>
public enum AddonRateLimit
{
    Api,
    Auth,
    Media,
    Hooks,
    Search,
}
