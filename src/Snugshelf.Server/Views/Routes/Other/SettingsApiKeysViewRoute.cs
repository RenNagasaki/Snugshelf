using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Devices;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Enrichment;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>settings/api-keys</c> (VIEWS.md 8.3, D138): the own API keys over <c>listApiKeys</c> (<c>ApiKeyView</c> with state
/// and last use in <c>labels.subtitle</c>), "Delete" on each entry that carries <c>view.actions.delete</c>
/// (<c>deleteApiKey</c>, confirmed). A new key is shown only in the answer of <c>createApiKey</c>, which no view action
/// can show, so "Create API key" opens the WebUI devices page (a hand-off without a web engine).
/// </summary>
public sealed class SettingsApiKeysViewRoute(ApiKeyService keys, WebUiPages pages, ViewModels models, IServerTexts texts) : IViewRoute
{
    public const string Key = "api-keys";
    public const string LeadSection = "lead";
    public const string KeysSection = "keys";

    public string Pattern => "settings/api-keys";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);
        var own = await keys.ListAsync(request.UserId, cancellationToken).ConfigureAwait(false);

        var model = EnrichedModels.ApiKeyView;
        var delete = ViewBlocks.Button(Text(TextKeys.OtherApiKeysDelete),
            EntryActions.Call(model, ModelActions.Delete, OtherBlocks.Refresh(KeysSection),
                OtherBlocks.Destructive(Text(TextKeys.OtherApiKeysDelete), Text(TextKeys.OtherApiKeysDeleteConfirm))),
            style: "destructive");
        return SettingsTabs.Document(request, texts, Key,
        [
            ViewBlocks.Section(LeadSection, ViewBlocks.Text(Text(TextKeys.OtherApiKeysLead), "secondary"), Text(TextKeys.OtherSettingsTabApiKeys)),
            ViewBlocks.Section(KeysSection,
                ViewBlocks.ListOf("list", OtherBlocks.BoundRow("name", "labels.subtitle", delete)),
                data: models.List(model, own, SourceLink.For("listApiKeys", "users/me/api-keys")),
                empty: ViewBlocks.EmptyState(Text(TextKeys.OtherApiKeysEmpty))),
            ViewBlocks.Section("create", pages.Button(Text(TextKeys.OtherApiKeysCreate), WebUiPages.Devices, "secondary")),
        ]);
    }
}
