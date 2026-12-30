using System.Reflection;
using System.Text.Json;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Arr.Tests;

public sealed class OperationsRegistrationTests
{
    [Fact]
    public void The_addon_registers_exactly_what_its_manifest_lists()
    {
        var builder = DispatchProxy.Create<IFirstPartyBuilder, ClientRegistrationTests.RecordingBuilder>();
        new ArrAddon().Configure(builder);
        var registered = ((ClientRegistrationTests.RecordingBuilder)(object)builder).Calls
            .Select(call => (List: call.Method switch
            {
                nameof(IAddonBuilder.AddRequestBackend) => "requestBackends",
                nameof(IAddonBuilder.AddMediaManager) => "mediaManagers",
                nameof(IAddonBuilder.AddAuditKind) => "auditKinds",
                nameof(IFirstPartyBuilder.HandleLegacy) => "legacyOperations",
                _ => call.Method,
            }, Name: (string)call.Arguments[0]!)).ToList();

        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "addon.json")));
        var listed = manifest.RootElement.GetProperty("contributes").EnumerateObject()
            .SelectMany(p => p.Value.EnumerateArray().Select(v => (List: p.Name, Name: v.GetString()!))).ToList();

        Assert.Equal(listed.Order(), registered.Order());
        Assert.Equal([("auditKinds", 1), ("legacyOperations", 12), ("mediaManagers", 2), ("requestBackends", 2)],
            registered.CountBy(r => r.List).Select(c => (c.Key, c.Value)).Order());
    }
}
