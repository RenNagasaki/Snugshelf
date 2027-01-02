using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Plex.Tests;

public sealed class ClientRegistrationTests
{
    private static RecordingBuilder Register()
    {
        var builder = DispatchProxy.Create<IAddonBuilder, RecordingBuilder>();
        ClientRegistration.Register(builder);
        return (RecordingBuilder)(object)builder;
    }

    [Fact]
    public void The_client_and_what_goes_with_it_are_singletons() =>
        Assert.Equal(
            [(typeof(PlexBudget), ServiceLifetime.Singleton), (typeof(PlexClient), ServiceLifetime.Singleton), (typeof(PlexConnectionCache), ServiceLifetime.Singleton),
                (typeof(PlexGuidCache), ServiceLifetime.Singleton), (typeof(PlexClientIdentity), ServiceLifetime.Singleton)],
            Register().Services.Select(s => (s.ServiceType, s.Lifetime)));

    [Fact]
    public void The_only_setting_is_the_wait_of_2_seconds_allowed_from_0_to_60()
    {
        var call = Assert.Single(Register().Calls);

        Assert.Equal((nameof(IAddonBuilder.AddSetting), typeof(TimeSpan), "retry-delay", TimeSpan.FromSeconds(2)),
            (call.Method, call.Type, (string)call.Arguments[0]!, (TimeSpan)call.Arguments[1]!));
        var rule = (Func<TimeSpan, string?>)call.Arguments[2]!;
        Assert.Equal([true, true, false, false],
            new[] { TimeSpan.Zero, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60.1), TimeSpan.FromSeconds(-1) }.Select(v => rule(v) is null));
    }
}
