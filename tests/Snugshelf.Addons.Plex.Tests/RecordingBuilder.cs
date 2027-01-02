using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Plex.Tests;

/// <summary>Keeps every call; its service collection is a real one. Create it with <see cref="DispatchProxy"/>.</summary>
internal class RecordingBuilder : DispatchProxy
{
    public ServiceCollection Services { get; } = [];

    public List<(string Method, Type? Type, object?[] Arguments)> Calls { get; } = [];

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod!.Name == "get_" + nameof(IAddonBuilder.Services))
            return Services;
        Calls.Add((targetMethod.Name, targetMethod.GetGenericArguments().FirstOrDefault(), args!));
        return null;
    }
}
