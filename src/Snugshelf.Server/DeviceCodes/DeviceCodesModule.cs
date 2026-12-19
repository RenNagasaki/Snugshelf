namespace Snugshelf.Server.DeviceCodes;

/// <summary>Device code login (D138).</summary>
public static class DeviceCodesModule
{
    public static IServiceCollection AddSnugshelfDeviceCodes(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<DeviceCodeLimits>();
        services.AddSingleton<DeviceCodeService>();
        return services;
    }
}
