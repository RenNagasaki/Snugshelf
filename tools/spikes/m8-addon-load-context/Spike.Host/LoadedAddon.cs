using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Spike.Addons.Abstractions;

namespace Spike.Host;

internal sealed class AddonBuilder(IItemQuery items) : IAddonBuilder
{
    public IServiceCollection Services { get; } = new ServiceCollection();

    public IItemQuery Items { get; } = items;
}

/// <summary>An addon loaded in its own context, or the step at which loading failed.</summary>
internal sealed class LoadedAddon
{
    public required string Name { get; init; }

    public required string Folder { get; init; }

    public required AddonLoadContext Context { get; init; }

    public Type? EntryType { get; private set; }

    public IAddonProbe? Probe { get; private set; }

    public string? FailedStep { get; private set; }

    public Exception? Error { get; private set; }

    public static LoadedAddon Load(string name, string folder, IItemQuery items)
    {
        var main = Path.Combine(folder, "Spike.Addon." + char.ToUpperInvariant(name[0]) + name[1..] + ".dll");
        var addon = new LoadedAddon { Name = name, Folder = folder, Context = new AddonLoadContext("addon:" + name, main) };
        var step = "load";
        try
        {
            var assembly = addon.Context.LoadFromAssemblyPath(main);
            step = "type";
            addon.EntryType = assembly.GetTypes().Single(t => t.IsClass && t.GetInterfaces().Any(i => i.FullName == typeof(IAddon).FullName));
            var instance = (IAddon)Activator.CreateInstance(addon.EntryType)!;
            step = "configure";
            var builder = new AddonBuilder(items);
            instance.Configure(builder);
            step = "resolve";
            addon.Probe = builder.Services.BuildServiceProvider().GetRequiredService<IAddonProbe>();
        }
        catch (Exception e)
        {
            addon.FailedStep = step;
            addon.Error = e;
        }
        return addon;
    }

    public static string Describe(Exception e)
    {
        var inner = e switch
        {
            TargetInvocationException { InnerException: { } i } => i,
            ReflectionTypeLoadException { LoaderExceptions: [{ } first, ..] } => first,
            TypeInitializationException { InnerException: { } i } => i,
            _ => e,
        };
        var file = inner switch
        {
            FileLoadException f => f.FileName,
            FileNotFoundException f => f.FileName,
            _ => null,
        };
        var text = e == inner ? inner.GetType().Name : e.GetType().Name + "/" + inner.GetType().Name;
        return file is null ? text : text + " file=" + file.Split(',')[0] + " requested=" + RequestedVersion(file);
    }

    private static string RequestedVersion(string displayName)
    {
        var part = displayName.Split(',').Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("Version=", StringComparison.Ordinal));
        return part?["Version=".Length..] ?? "?";
    }
}
