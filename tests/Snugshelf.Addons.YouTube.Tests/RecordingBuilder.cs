using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Jobs;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>One call on the builder: the method, its type argument and its arguments.</summary>
internal sealed record Registration(string Method, Type? Type, IReadOnlyList<object?> Arguments);

/// <summary>A builder that keeps every registration in order; its service collection is a real one.</summary>
internal class RecordingBuilder : DispatchProxy
{
    private readonly AddonContext _context = new("snugshelf.youtube", "0.1.0", AppContext.BaseDirectory, NullLoggerFactory.Instance, TimeProvider.System);
    private readonly ServiceCollection _services = [];
    private readonly List<Registration> _registrations = [];

    public static (IServiceCollection Services, IReadOnlyList<Registration> Registrations) Configure(IAddon addon)
    {
        var builder = Create<IFirstPartyBuilder, RecordingBuilder>();
        addon.Configure(builder);
        var recorder = (RecordingBuilder)(object)builder;
        return (recorder._services, recorder._registrations);
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        switch (targetMethod!.Name)
        {
            case "get_" + nameof(IAddonBuilder.Context):
                return _context;
            case "get_" + nameof(IAddonBuilder.Services):
                return _services;
        }
        _registrations.Add(new Registration(targetMethod.Name, targetMethod.IsGenericMethod ? targetMethod.GetGenericArguments()[0] : null, args ?? []));
        return targetMethod.Name == nameof(IAddonBuilder.AddLock) ? new AddonLockKey(_context.Id, (string)args![0]!, (int)args[1]!) : null;
    }
}
