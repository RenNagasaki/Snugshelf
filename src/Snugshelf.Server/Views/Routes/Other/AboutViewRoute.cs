using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Catalogue.Providers;
using Snugshelf.Metadata.Discover;
using Snugshelf.Server.Api;
using Snugshelf.Server.Appearance;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Enrichment;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>about</c> (VIEWS.md 8.2): server name and logo, the version, the source code offer of AGPL-3.0 section 13 (an
/// <c>openUrl</c> to the source of the running version, a hand-off without a web engine), the attribution notice of every
/// registered catalogue provider that has one (whether active or not: a notice is about the software, not the
/// configuration) and the bundled programs with their sources. The full third-party license text can be hundreds of KiB, more than a document
/// may carry, so it opens on the WebUI about page. Sources: <c>getSystemInfo</c>, <c>getThirdPartyLicenses</c>,
/// <c>getAppearance</c>.
/// </summary>
public sealed class AboutViewRoute(
    ISystemInfo system, IThirdPartyLicenses licenses, AppearanceService appearance, WebUiPages pages, IServerTexts texts,
    ICatalogueProviderRegistry catalogue, ICatalogueProviders providers, CatalogueLabels labels) : IViewRoute
{
    public const string Route = "about";
    public const string ServerSection = "server";
    public const string SourceSection = "source";
    public const string ProgramsSection = "programs";
    public const string LicensesSection = "licenses";

    public string Pattern => Route;

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        string Text(string key, IReadOnlyDictionary<string, object?>? arguments = null) => texts.Format(language, key, arguments);
        var info = system.Get();
        var look = await appearance.GetAsync(cancellationToken).ConfigureAwait(false);
        var serverName = look.ServerName ?? "Snugshelf";

        var server = new List<Block>();
        if (look.LogoUrl is { } logo)
            server.Add(new Block { Type = "image", V = 1, Props = ValueMap.Of(("url", logo), ("fit", "contain")), A11y = new BlockA11y { Label = serverName } });
        server.Add(ViewBlocks.Text(serverName, "title"));
        server.Add(ViewBlocks.Text(Text(TextKeys.OtherAboutVersion, new Dictionary<string, object?> { ["version"] = info.Version }), "secondary"));
        server.Add(ViewBlocks.Text(Text(TextKeys.OtherAboutLicense, new Dictionary<string, object?> { ["license"] = info.License }), "secondary"));

        var source = new List<Block> { ViewBlocks.Text(Text(TextKeys.OtherAboutAgpl), "body") };
        if (Uri.TryCreate(info.SourceUrl, UriKind.Absolute, out var sourceUrl) && sourceUrl.Scheme == Uri.UriSchemeHttps)
            source.Add(ViewBlocks.Button(Text(TextKeys.OtherAboutSource), new OpenUrlAction { Url = sourceUrl.AbsoluteUri }, style: "primary"));
        foreach (var provider in catalogue.All)
        {
            if (providers.Find(provider.Id)?.AttributionLabelKey is { } key)
                source.Add(ViewBlocks.Text(labels.Provider(language, provider.Id, provider.AddonId, key), "caption"));
        }

        var sections = new List<ViewSection>
        {
            ViewBlocks.Section(ServerSection, OtherBlocks.Stack("vertical", server)),
            ViewBlocks.Section(SourceSection, OtherBlocks.Stack("vertical", source), Text(TextKeys.OtherAboutSourceTitle)),
        };
        var programs = licenses.Get().Programs.Select(p =>
        {
            var name = new Dictionary<string, object?> { ["name"] = p.Name };
            Block[] buttons = Uri.TryCreate(p.SourceUrl, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps
                ? [ViewBlocks.Button(Text(TextKeys.OtherAboutProgramSource, name), new OpenUrlAction { Url = url.AbsoluteUri }, style: "plain")]
                : Array.Empty<Block>();
            return OtherBlocks.Row(p.Name, p.Version + LabelSet.Separator + p.License, buttons);
        }).ToList();
        if (programs.Count > 0)
            sections.Add(ViewBlocks.Section(ProgramsSection, OtherBlocks.List("list", programs), Text(TextKeys.OtherAboutPrograms)));
        sections.Add(ViewBlocks.Section(LicensesSection, pages.Button(Text(TextKeys.OtherAboutNotices), WebUiPages.About, "secondary")));

        return request.Document(Text(TextKeys.OtherAboutTitle), ViewKind.Page, sections);
    }
}
