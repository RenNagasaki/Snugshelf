using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Tmdb.Tests;

public sealed class RegistrationTests
{
    private static RecordingBuilder Configure()
    {
        var builder = DispatchProxy.Create<IAddonBuilder, RecordingBuilder>();
        ClientRegistration.Register(builder);
        MetadataRegistration.Register(builder);
        return (RecordingBuilder)(object)builder;
    }

    [Fact]
    public void The_metadata_provider_and_what_it_uses_are_singletons_with_the_id_tmdb()
    {
        var recorder = Configure();

        var call = Assert.Single(recorder.Calls, c => c.Method == nameof(IAddonBuilder.AddMetadataProvider));
        Assert.Equal((typeof(TmdbMetadataProvider), "tmdb"), (call.Type, call.Arguments[0]));
        Assert.Equal(
            [(typeof(TmdbBudget), ServiceLifetime.Singleton), (typeof(TmdbClient), ServiceLifetime.Singleton), (typeof(TmdbImages), ServiceLifetime.Singleton),
                (typeof(TmdbMetadataProvider), ServiceLifetime.Singleton)],
            recorder.Services.Select(s => (s.ServiceType, s.Lifetime)));
    }

    [Fact]
    public void The_settings_are_the_key_without_a_rule_and_the_wait_from_0_to_10_seconds()
    {
        var settings = Configure().Calls.Where(c => c.Method == nameof(IAddonBuilder.AddSetting)).ToList();

        Assert.Equal([("api-key", (object)"", typeof(string)), ("retry-delay", TimeSpan.FromSeconds(1), typeof(TimeSpan))],
            settings.Select(s => ((string)s.Arguments[0]!, s.Arguments[1]!, s.Type)));
        Assert.Null(settings[0].Arguments[2]);
        var rule = (Func<TimeSpan, string?>)settings[1].Arguments[2]!;
        Assert.Equal([true, true, false, false],
            new[] { TimeSpan.Zero, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10.1), TimeSpan.FromSeconds(-1) }.Select(v => rule(v) is null));
    }

    /// <summary>Keeps every call; its service collection is a real one.</summary>
    internal class RecordingBuilder : DispatchProxy
    {
        public ServiceCollection Services { get; } = [];

        public List<(string Method, Type Type, object?[] Arguments)> Calls { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == "get_" + nameof(IAddonBuilder.Services))
                return Services;
            Calls.Add((targetMethod.Name, targetMethod.GetGenericArguments()[0], args!));
            return null;
        }
    }
}
