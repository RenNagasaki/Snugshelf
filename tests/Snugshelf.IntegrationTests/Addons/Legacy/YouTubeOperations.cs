using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.Server.Api.YouTube;
using Snugshelf.Server.Tests.Addons.Packages;

namespace Snugshelf.IntegrationTests.Addons.Legacy;

/// <summary>
/// Builds a bundle with <see cref="YouTubeCaseAddon"/> as <c>snugshelf.youtube</c>, which answers three of the YouTube
/// operations the host declares.
/// </summary>
internal static class YouTubeOperations
{
    public const string AddonId = "snugshelf.youtube";

    /// <summary>Replaces the check of the old rows; the host declares the operations itself.</summary>
    public static void Declare(IServiceCollection services, IYouTubeOldRowsCheck check) => services.AddSingleton(check);

    public static string Bundle(FirstPartyHost first)
    {
        var folder = Path.Combine(first.Db.Root, "youtube-source");
        Directory.CreateDirectory(folder);
        File.Copy(typeof(YouTubeCaseAddon).Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
        File.WriteAllText(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = AddonId,
            ["version"] = "1.0.0",
            ["contract"] = ">=1.8 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = typeof(YouTubeCaseAddon).FullName },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "YouTube case" },
            // The data copy of the host writes version 1 before the first load.
            ["storeSchemaVersion"] = 1,
            ["contributes"] = new JsonObject
            {
                ["legacyOperations"] = new JsonArray("unlinkYouTubeAccount", "youTubeOAuthCallback", "setYouTubeChannelBell"),
            },
        }.ToJsonString());
        return first.Bundle(TestPackages.Build(folder, new TestPackageOptions { SigningKey = FirstPartyHost.BundleKey }));
    }
}

/// <summary>
/// Answers three of the YouTube operations. Unlink and callback leave a store row first, so a test sees whether they ran
/// before something else; <c>?busy=true</c> refuses the unlink, a callback without <c>code</c> is denied.
/// </summary>
public sealed class YouTubeCaseAddon : IAddon
{
    public const string UnlinkRow = "unlink-ran";
    public const string CallbackRow = "callback-ran";

    public void Configure(IAddonBuilder builder)
    {
        var firstParty = (IFirstPartyBuilder)builder;
        firstParty.HandleLegacy("unlinkYouTubeAccount", async request =>
        {
            await MarkAsync(request, UnlinkRow);
            return request.GetQuery("busy") is null ? AddonResult.NoContent() : AddonResult.Problem("youtube.busy", 409);
        });
        firstParty.HandleLegacy("youTubeOAuthCallback", async request =>
        {
            await MarkAsync(request, CallbackRow);
            return AddonResult.Redirect(request.GetQuery("code") is null ? "/account/youtube?linkError=youtube.oauth_denied" : "/account/youtube");
        });
        firstParty.HandleLegacy("setYouTubeChannelBell", async request => await request.ReadJsonAsync<Bell>() is { } bell
            ? AddonResult.Json(new Subscription(request.RouteValues["channelId"], "Channel", null, bell.On))
            : AddonResult.Problem("youtube.state_invalid", 400, "bell", null));
    }

    private static async Task MarkAsync(AddonLegacyRequest request, string row) =>
        await request.Services.GetRequiredService<IAddonStore>().SetAsync(AddonStoreTarget.Global(), row, JsonSerializer.SerializeToElement(true),
            cancellationToken: request.RequestAborted);

    private sealed record Bell(bool On);

    private sealed record Subscription(string ChannelId, string Title, string? ThumbUrl, bool Bell);
}
