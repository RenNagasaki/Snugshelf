using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Plex.Tests;

public sealed class AccountRegistrationTests
{
    private static RecordingBuilder Register()
    {
        var builder = DispatchProxy.Create<IAddonBuilder, RecordingBuilder>();
        AccountRegistration.Register(builder);
        return (RecordingBuilder)(object)builder;
    }

    [Fact]
    public void The_three_capabilities_belong_to_the_source_plex() =>
        Assert.Equal(
            [(nameof(IAddonBuilder.AddImportWatchlists), typeof(PlexWatchlists), "plex"),
                (nameof(IAddonBuilder.AddImportAccountProfiles), typeof(PlexAccountProfiles), "plex"),
                (nameof(IAddonBuilder.AddImportSelfImport), typeof(PlexSelfImport), "plex")],
            Register().Calls.Select(c => (c.Method, c.Type!, (string)c.Arguments[0]!)));

    [Fact]
    public void Everything_is_a_singleton() =>
        Assert.Equal(
            [(typeof(PlexTvApi), ServiceLifetime.Singleton), (typeof(PlexWatchlists), ServiceLifetime.Singleton),
                (typeof(PlexAccountProfiles), ServiceLifetime.Singleton), (typeof(PlexSelfImport), ServiceLifetime.Singleton)],
            Register().Services.Select(s => (s.ServiceType, s.Lifetime)));
}
