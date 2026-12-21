using Microsoft.AspNetCore.Http;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.People;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Items;

/// <summary>
/// <c>person/{id}</c> (VIEWS.md 8.2): <c>personHeader</c> over <c>getPerson</c>, the person's titles in the viewer's
/// libraries as a <c>posterGrid</c> (<c>listItems?personId=</c>) and their catalogue titles as a <c>hubRow</c>
/// (<c>getPersonTitles</c>, empty while the provider is down, left out with 409 without an active catalogue provider). 404 by the
/// rule of <c>getPerson</c>.
/// </summary>
public sealed class PersonViewRoute(PersonService people, ItemGridSections grids, ViewModels models, IServerTexts texts) : IViewRoute
{
    public const string HeaderSection = "header";
    public const string TitlesSection = "titles";
    public const string OtherSection = "other";

    public string Pattern => "person/{id:guid}";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        var id = request.Id();
        if ((await people.GetAsync(request.Viewer, id, cancellationToken).ConfigureAwait(false)).Value is not { } person)
            return null;
        var header = ViewBlocks.Section(
            HeaderSection,
            new Block
            {
                Type = "personHeader",
                V = 1,
                Props = ValueMap.Of(
                    ("name", PropValue.Bind("name")),
                    ("photo", PropValue.Bind("view.poster")),
                    ("knownFor", PropValue.Bind("knownFor")),
                    ("biography", PropValue.Bind("biography"))),
            },
            data: models.Single("PersonView", person, SourceLink.For("getPerson", $"people/{id}")));
        var sections = new List<ViewSection> { header };
        if (person.Items.Count > 0)
        {
            var grid = await grids.GridAsync(request, TitlesSection, new ItemQuery(null, null, null, null, null, false, null, null, PersonIds: [id]),
                ("personId", id), null, cancellationToken).ConfigureAwait(false);
            sections.Add(grid with { Title = texts.Format(language, TextKeys.ViewItemsPersonTitles), A11y = new SectionA11y { Heading = 2 } });
        }

        var found = await people.TitlesAsync(request.Viewer, id, cancellationToken).ConfigureAwait(false);
        if (found.Status == StatusCodes.Status409Conflict)
            return request.Document(person.Name, ViewKind.Page, sections);
        var titles = found.Value ?? [];
        sections.Add(ViewBlocks.Section(
            OtherSection,
            ViewBlocks.ListOf("hubRow", ViewBlocks.ItemCard()),
            title: texts.Format(language, TextKeys.ViewItemsPersonOther),
            data: models.List("DiscoverEntry", titles, SourceLink.For("getPersonTitles", $"people/{id}/titles")),
            staleOn: [ClientEventTypes.RequestChanged]));
        return request.Document(person.Name, ViewKind.Page, sections);
    }
}
