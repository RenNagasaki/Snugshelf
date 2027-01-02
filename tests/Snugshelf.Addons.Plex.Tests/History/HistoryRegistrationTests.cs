using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Plex.Tests;

public sealed class HistoryRegistrationTests
{
    [Fact]
    public void The_source_is_a_singleton_under_the_stored_name_plex()
    {
        var builder = DispatchProxy.Create<IAddonBuilder, RecordingBuilder>();
        HistoryRegistration.Register(builder);
        var recorded = (RecordingBuilder)(object)builder;

        var (method, type, arguments) = Assert.Single(recorded.Calls);
        Assert.Equal((nameof(IAddonBuilder.AddImportSource), typeof(PlexSource), "plex"), (method, type, (string)arguments[0]!));
        Assert.Equal([(typeof(PlexSource), ServiceLifetime.Singleton)], recorded.Services.Select(s => (s.ServiceType, s.Lifetime)));
    }
}
