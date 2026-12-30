using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr.Tests;

public sealed class ArrConnectionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("http://arr.example.org/sonarr", "http://arr.example.org/sonarr/")]
    [InlineData("http://arr.example.org:8989/", "http://arr.example.org:8989/")]
    public async Task A_service_connects_with_the_key_read_for_its_id(string baseUrl, string expected)
    {
        var settings = new ArrServiceSettings { PathMappings = [new PathMapping("/tv", "/media/tv")], RemoveEntryAfterDelete = true };
        var service = ArrFixture.Service("sonarr", settings, baseUrl);
        var asked = new List<Guid>();

        var instance = await ArrConnections.ConnectAsync(service, (id, _) =>
        {
            asked.Add(id);
            return Task.FromResult<string?>("secret");
        }, Ct);

        Assert.Equal([service.Id], asked);
        Assert.Equal(new ArrConnection(ArrKind.Sonarr, new Uri(expected), "secret"), instance.Connection);
        Assert.Equal((service.Id, ArrKind.Sonarr, true), (instance.Id, instance.Kind, instance.Settings.RemoveEntryAfterDelete));
        Assert.Equal([new PathMapping("/tv", "/media/tv")], instance.Mappings);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Without_a_readable_key_there_is_no_connection_but_the_settings_stay(string? key)
    {
        var service = ArrFixture.Service("radarr", new ArrServiceSettings { PathMappings = [new PathMapping("/m", "/media/m")] });

        var instance = await ArrConnections.ConnectAsync(service, (_, _) => Task.FromResult(key), Ct);

        Assert.Null(instance.Connection);
        Assert.Equal([new PathMapping("/m", "/media/m")], instance.Mappings);
    }

    [Fact]
    public async Task A_service_deleted_meanwhile_is_the_failure_of_the_host()
    {
        var gone = new AddonServiceException(AddonServiceCodes.NotFound);

        var failure = await Assert.ThrowsAsync<AddonServiceException>(() =>
            ArrConnections.ConnectAsync(ArrFixture.Service("radarr"), (_, _) => Task.FromException<string?>(gone), Ct));

        Assert.Same(gone, failure);
    }

    [Fact]
    public void Unreadable_settings_read_as_no_mappings_and_entries_that_stay()
    {
        var instance = ArrConnections.Connect(ArrFixture.Service("radarr") with { SettingsJson = "{broken" }, "secret");

        Assert.Empty(instance.Mappings);
        Assert.False(instance.Settings.RemoveEntryAfterDelete);
    }
}
