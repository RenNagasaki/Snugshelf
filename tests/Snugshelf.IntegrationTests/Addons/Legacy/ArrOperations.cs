using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.Server.Tests.Addons.Packages;

namespace Snugshelf.IntegrationTests.Addons.Legacy;

/// <summary>A bundle with <see cref="ArrCaseAddon"/> as <c>snugshelf.arr</c>, answering every *arr operation the host declares.</summary>
internal static class ArrOperations
{
    public static string Bundle(FirstPartyHost first)
    {
        var folder = Path.Combine(first.Db.Root, "arr-source");
        Directory.CreateDirectory(folder);
        File.Copy(typeof(ArrCaseAddon).Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
        File.WriteAllText(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = "snugshelf.arr",
            ["version"] = "1.0.0",
            ["contract"] = ">=1.8 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = typeof(ArrCaseAddon).FullName },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "Arr case" },
            ["contributes"] = new JsonObject { ["legacyOperations"] = new JsonArray([.. ArrCaseAddon.Operations.Select(o => JsonValue.Create(o))]) },
        }.ToJsonString());
        return first.Bundle(TestPackages.Build(folder, new TestPackageOptions { SigningKey = FirstPartyHost.BundleKey }));
    }
}

/// <summary>
/// Answers every *arr operation with what reached it: operation, route values, caller and body. <c>?pending=n</c> refuses with
/// the count of open duties. The body of <c>createArrInstance</c> goes through a type of the addon.
/// </summary>
public sealed class ArrCaseAddon : IAddon
{
    public static readonly string[] Operations =
    [
        "listArrInstances", "getArrInstance", "createArrInstance", "updateArrInstance", "deleteArrInstance", "testArrInstance",
        "renewArrWebhookSecret", "listArrLibraryCoverage", "createArrRequestTarget", "updateArrRequestTarget", "deleteArrRequestTarget", "arrWebhook",
    ];

    public void Configure(IAddonBuilder builder)
    {
        var firstParty = (IFirstPartyBuilder)builder;
        foreach (var operation in Operations)
            firstParty.HandleLegacy(operation, request => AnswerAsync(operation, request));
    }

    private static async Task<AddonResult> AnswerAsync(string operation, AddonLegacyRequest request)
    {
        if (request.GetQuery("pending") is { } pending)
        {
            return AddonResult.Problem("arr.unmonitor_pending", 409, "count",
                new Dictionary<string, object?> { ["count"] = int.Parse(pending, System.Globalization.CultureInfo.InvariantCulture) });
        }
        object? body = operation == "createArrInstance" ? await request.ReadJsonAsync<Instance>() : await request.ReadJsonAsync<JsonElement?>();
        return AddonResult.Json(new Reached(operation, request.RouteValues, request.CallerId, body));
    }

    private enum Kind
    {
        Sonarr,
        Radarr,
    }

    private sealed record Mapping(string From, string To);

    private sealed record Instance(Kind? Kind, string? Name, IReadOnlyList<Mapping>? PathMappings, bool? RemoveEntryAfterDelete);

    private sealed record Reached(string Operation, IReadOnlyDictionary<string, string> Route, Guid? CallerId, object? Body);
}
