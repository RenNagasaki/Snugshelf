using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Security;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>What the addon registers and what its manifest lists; the host refuses a registration the manifest hides.</summary>
public sealed class YouTubeAddonTests
{
    [Fact]
    public void The_library_type_and_its_sources_are_registered_in_the_order_of_the_header()
    {
        var registrations = RecordingBuilder.Configure(new YouTubeAddon()).Registrations;

        var type = Assert.Single(registrations, r => r.Method == nameof(IAddonBuilder.AddLibraryType));
        Assert.Equal((typeof(YouTubeType), "youtube"), (type.Type, type.Arguments[0]));
        Assert.Equal(
        [
            ("youtube", AddonCspDirective.ImgSrc, "i.ytimg.com"),
            ("youtube", AddonCspDirective.ImgSrc, "yt3.ggpht.com"),
            ("youtube", AddonCspDirective.ImgSrc, "yt3.googleusercontent.com"),
            ("youtube", AddonCspDirective.FrameSrc, "www.youtube-nocookie.com"),
        ], registrations.Where(r => r.Method == nameof(IFirstPartyBuilder.AddLibraryCspSource))
            .Select(r => ((string)r.Arguments[0]!, (AddonCspDirective)r.Arguments[1]!, (string)r.Arguments[2]!)));
    }

    [Fact]
    public void Every_registration_is_listed_in_the_manifest()
    {
        var registered = RecordingBuilder.Configure(new YouTubeAddon()).Registrations.Select(ManifestEntry).OfType<(string List, string Name)>().ToList();

        Assert.Contains(("libraryTypes", "youtube"), registered);
        Assert.DoesNotContain(registered, r => !Contributes(r.List).Contains(r.Name));
    }

    [Fact]
    public void The_manifest_lists_the_16_operations_and_the_names_of_the_addon()
    {
        Assert.Equal(16, Contributes("legacyOperations").Count);
        Assert.Equal(Constants(typeof(YouTubeOperations)), Contributes("legacyOperations").Order(StringComparer.Ordinal));
        Assert.Equal(Constants(typeof(YouTubeNames)), new[]
        {
            "libraryTypes", "locks", "auditKinds", "jobs", "timers", "steps", "notificationKinds", "routes", "settingsTabs",
        }.SelectMany(Contributes).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_client_and_its_quota_gate_live_as_long_as_the_addon()
    {
        var services = RecordingBuilder.Configure(new YouTubeAddon()).Services;

        Assert.Equal(ServiceLifetime.Singleton, Assert.Single(services, d => d.ServiceType == typeof(YouTubeApi)).Lifetime);
        Assert.Equal(ServiceLifetime.Singleton, Assert.Single(services, d => d.ServiceType == typeof(YouTubeQuota)).Lifetime);
    }

    /// <summary>The list and entry of the manifest for a registration, <c>null</c> for one no list names by an argument.</summary>
    private static (string List, string Name)? ManifestEntry(Registration registration)
    {
        var arguments = registration.Arguments;
        return registration.Method switch
        {
            nameof(IAddonBuilder.AddLibraryType) => ("libraryTypes", (string)arguments[0]!),
            nameof(IFirstPartyBuilder.AddLibraryCspSource) =>
                ("csp", ((AddonCspDirective)arguments[1]! == AddonCspDirective.FrameSrc ? "frame-src " : "img-src ") + arguments[2]),
            nameof(IFirstPartyBuilder.HandleLegacy) => ("legacyOperations", (string)arguments[0]!),
            nameof(IAddonBuilder.AddLock) => ("locks", (string)arguments[0]!),
            nameof(IAddonBuilder.AddAuditKind) => ("auditKinds", (string)arguments[0]!),
            nameof(IAddonBuilder.AddJob) => ("jobs", (string)arguments[0]!),
            nameof(IAddonBuilder.AddTimer) => ("timers", (string)arguments[0]!),
            nameof(IAddonBuilder.AddNotificationKind) => ("notificationKinds", (string)arguments[0]!),
            nameof(IAddonBuilder.AddViewRoute) => ("routes", (string)arguments[0]!),
            nameof(IAddonBuilder.AddSettingsTab) => ("settingsTabs", (string)arguments[0]!),
            nameof(IAddonBuilder.AddLibraryView) or nameof(IAddonBuilder.AddHousekeepingStep) or nameof(IAddonBuilder.OnUserDeleting) => null,
            _ => throw new InvalidOperationException($"{registration.Method} has no manifest list here."),
        };
    }

    private static IReadOnlyList<string> Contributes(string list)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "addon.json")));
        return [.. manifest.RootElement.GetProperty("contributes").GetProperty(list).EnumerateArray().Select(e => e.GetString()!)];
    }

    private static IEnumerable<string> Constants(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetRawConstantValue()!).Order(StringComparer.Ordinal);
}
