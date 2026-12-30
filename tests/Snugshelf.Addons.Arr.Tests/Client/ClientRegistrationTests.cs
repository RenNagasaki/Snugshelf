using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Arr.Tests;

public sealed class ClientRegistrationTests
{
    [Fact]
    public void The_client_and_what_goes_with_it_are_singletons()
    {
        var builder = DispatchProxy.Create<IFirstPartyBuilder, RecordingBuilder>();

        ClientRegistration.Register(builder);

        var recorder = (RecordingBuilder)(object)builder;
        Assert.Equal(
            [(typeof(ArrBudget), ServiceLifetime.Singleton), (typeof(ArrApi), ServiceLifetime.Singleton), (typeof(ArrEntryLoader), ServiceLifetime.Singleton)],
            recorder.Services.Select(s => (s.ServiceType, s.Lifetime)));
        Assert.Empty(recorder.Calls);
    }

    [Fact]
    public void The_addon_registers_the_client()
    {
        var builder = DispatchProxy.Create<IFirstPartyBuilder, RecordingBuilder>();

        new ArrAddon().Configure(builder);

        Assert.Single(((RecordingBuilder)(object)builder).Services, s => s.ServiceType == typeof(ArrApi));
    }

    /// <summary>Keeps every call; its service collection is a real one.</summary>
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
}
