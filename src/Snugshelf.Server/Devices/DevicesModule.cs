namespace Snugshelf.Server.Devices;

/// <summary>API keys and device management (D138): key check, key cache, services of both endpoint files.</summary>
public static class DevicesModule
{
    public static IServiceCollection AddSnugshelfDevices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<Auth.ApiKeyCache>();
        services.AddSingleton<IApiKeyAuthenticator, ApiKeyAuthenticator>();
        services.AddSingleton<DeviceService>();
        services.AddSingleton<ApiKeyService>();
        return services;
    }
}
