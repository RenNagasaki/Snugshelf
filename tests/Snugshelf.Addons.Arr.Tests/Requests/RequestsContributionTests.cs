using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Arr.Tests;

/// <summary>What the manifest, the texts and the registration tell the host.</summary>
public sealed class RequestsContributionTests
{
    private static Dictionary<string, string> Texts(string language) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "translations", language + ".json")))!;

    [Fact]
    public void The_manifest_lists_every_contribution_of_the_addon()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "addon.json")));

        Assert.Equal(
            [
                "requestBackends: sonarr radarr",
                "mediaManagers: sonarr radarr",
                "auditKinds: webhook-secret-issued",
                "legacyOperations: listArrInstances getArrInstance createArrInstance updateArrInstance deleteArrInstance testArrInstance renewArrWebhookSecret "
                    + "listArrLibraryCoverage createArrRequestTarget updateArrRequestTarget deleteArrRequestTarget arrWebhook",
            ],
            document.RootElement.GetProperty("contributes").EnumerateObject()
                .Select(p => $"{p.Name}: {string.Join(' ', p.Value.EnumerateArray().Select(v => v.GetString()))}"));
    }

    [Fact]
    public void The_backends_are_singletons_registered_Sonarr_first()
    {
        var builder = DispatchProxy.Create<IFirstPartyBuilder, ClientRegistrationTests.RecordingBuilder>();

        RequestsRegistration.Register(builder);

        var recorder = (ClientRegistrationTests.RecordingBuilder)(object)builder;
        Assert.Equal(
            [("AddRequestBackend", typeof(SonarrRequestBackend), "sonarr"), ("AddRequestBackend", typeof(RadarrRequestBackend), "radarr")],
            recorder.Calls.Select(c => (c.Method, c.Type!, (string)c.Arguments[0]!)));
        Assert.Equal(
            [(typeof(ArrRequestSender), ServiceLifetime.Singleton), (typeof(SonarrRequestBackend), ServiceLifetime.Singleton), (typeof(RadarrRequestBackend), ServiceLifetime.Singleton)],
            recorder.Services.Select(s => (s.ServiceType, s.Lifetime)));
    }

    [Theory]
    [InlineData("en", "Choose at most {max} tags from the list.")]
    [InlineData("de", "W\u00E4hl h\u00F6chstens {max} Tags aus der Liste.")]
    public void Every_label_and_every_text_of_a_refused_override_exists(string language, string tags)
    {
        var texts = Texts(language);

        Assert.Equal(
            [
                "mediaManagers.radarr", "mediaManagers.sonarr", "problems.overrides_invalid", "problems.overrides_invalid.json",
                "problems.overrides_invalid.profile", "problems.overrides_invalid.root_folder", "problems.overrides_invalid.tags",
                "requestBackends.radarr", "requestBackends.sonarr",
            ],
            texts.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(("Sonarr", "Radarr", "Sonarr", "Radarr", tags),
            (texts["requestBackends.sonarr"], texts["requestBackends.radarr"], texts["mediaManagers.sonarr"], texts["mediaManagers.radarr"],
                texts["problems.overrides_invalid.tags"]));
        Assert.Contains("{max}", texts["problems.overrides_invalid.root_folder"], StringComparison.Ordinal);
    }
}
