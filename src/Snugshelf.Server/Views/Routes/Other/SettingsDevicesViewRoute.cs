using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Devices;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Enrichment;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>settings/devices</c> (VIEWS.md 8.3, D138): the own signed-in devices over <c>listOwnDevices</c> (<c>DeviceView</c>
/// with platform and last use in <c>labels.subtitle</c>), "Revoke" on each entry that carries
/// <c>view.actions.revoke</c> (<c>revokeOwnDevice</c>, confirmed), and the way to <c>link</c> a TV or console.
/// </summary>
public sealed class SettingsDevicesViewRoute(DeviceService devices, ViewModels models, IServerTexts texts) : IViewRoute
{
    public const string Key = "devices";
    public const string DevicesSection = "devices";

    public string Pattern => "settings/devices";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);
        var own = await devices.ListOwnAsync(request.UserId, SnugshelfClaims.DeviceId(request.User), cancellationToken).ConfigureAwait(false);

        var model = EnrichedModels.DeviceView;
        var revoke = ViewBlocks.Button(Text(TextKeys.OtherDevicesRevoke),
            EntryActions.Call(model, ModelActions.Revoke, OtherBlocks.Refresh(DevicesSection),
                OtherBlocks.Destructive(Text(TextKeys.OtherDevicesRevoke), Text(TextKeys.OtherDevicesRevokeConfirm))),
            style: "destructive");
        return SettingsTabs.Document(request, texts, Key,
        [
            ViewBlocks.Section(DevicesSection,
                ViewBlocks.ListOf("list", OtherBlocks.BoundRow("name", "labels.subtitle", revoke)),
                Text(TextKeys.OtherDevicesTitle),
                data: models.List(model, own, SourceLink.For("listOwnDevices", "users/me/devices")),
                empty: ViewBlocks.EmptyState(Text(TextKeys.OtherDevicesEmpty))),
            ViewBlocks.Section("link", ViewBlocks.Button(Text(TextKeys.OtherLinkTitle), new NavigateAction { Route = LinkViewRoute.Route }, style: "secondary")),
        ]);
    }
}
