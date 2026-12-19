using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Core.LiveTv;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>livetv/channels/{id}/schedule</c> (VIEWS.md 8.2, kind <c>form</c>): the blocks of the schedule as a
/// <c>sortableList</c>, each a group with name, start time and days (fields <c>blocks.&lt;n&gt;.name</c>, ...), the whole
/// schedule (blocks with their slots, fillers, <c>version</c>) as the form values submitted to
/// <c>replaceChannelSchedule</c>. Move and remove buttons call the same operation with the stored schedule changed
/// accordingly. Slots and fillers need item and preset pickers, so they open on the WebUI schedule page. Only for users
/// who may edit the channel, else 404. Source: <c>getChannelSchedule</c>; stale on <c>channel:{id}</c>.
/// </summary>
public sealed class ChannelScheduleViewRoute(ILiveTvChannels channels, ViewModels models, WebUiPages pages, IServerTexts texts) : IViewRoute
{
    public const string ScheduleSection = "schedule";

    private static readonly DayOfWeek[] Week =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    public string Pattern => "livetv/channels/{id:guid}/schedule";

    public static string RouteOf(Guid channelId) => $"livetv/channels/{channelId}/schedule";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var id = request.Id();
        if ((await channels.GetAsync(request.Viewer, id, cancellationToken).ConfigureAwait(false)).Value is not { CanEdit: true } channel)
            return null;
        if ((await channels.GetScheduleAsync(request.Viewer, id, cancellationToken).ConfigureAwait(false)).Value is not { } schedule)
            return null;
        var language = request.Language;
        string Text(string key, IReadOnlyDictionary<string, object?>? arguments = null) => texts.Format(language, key, arguments);
        var stored = models.Object(schedule);
        var blocks = stored["blocks"]!.AsArray().Select(b => b!).ToList();
        var url = $"channels/{id}/schedule";
        var days = LanguageCultures.Of(LanguageCultures.Normalize(language)).DateTimeFormat;

        CallAction Replace(IEnumerable<JsonNode> order) =>
            OtherBlocks.Call("replaceChannelSchedule", "PUT", url,
                ValueMap.Of(("blocks", new JsonArray([.. order.Select(b => b.DeepClone())])), ("fillers", stored["fillers"]!.DeepClone()), ("version", schedule.Version)),
                OtherBlocks.Refresh(ScheduleSection));

        var rows = new List<Block>();
        for (var i = 0; i < schedule.Blocks.Count; i++)
        {
            var block = schedule.Blocks[i];
            var label = Text(TextKeys.OtherScheduleBlock, new Dictionary<string, object?> { ["n"] = i + 1 });
            var title = string.IsNullOrWhiteSpace(block.Name) ? label : $"{label}: {block.Name}";
            var index = i;
            var buttons = SortableRows.MoveButtons(texts, language, title, blocks, i, Replace).ToList();
            buttons.Add(ViewBlocks.Button(Text(TextKeys.OtherScheduleRemove, new Dictionary<string, object?> { ["label"] = title }),
                Replace(blocks.Where((_, n) => n != index)) with
                {
                    Confirm = OtherBlocks.Destructive(Text(TextKeys.OtherScheduleRemove, new Dictionary<string, object?> { ["label"] = title }), Text(TextKeys.OtherScheduleRemoveConfirm)),
                },
                style: "destructive"));
            rows.Add(OtherBlocks.Group(title,
            [
                OtherBlocks.Field("textField", $"blocks.{i}.name", Text(TextKeys.OtherScheduleBlockName), maxLength: 200),
                OtherBlocks.Field("textField", $"blocks.{i}.startLocal", Text(TextKeys.OtherScheduleStart), help: Text(TextKeys.OtherScheduleStartHelp)),
                OtherBlocks.Field("multiSelect", $"blocks.{i}.days", Text(TextKeys.OtherScheduleDays),
                    options: Week.Select(d => ((string?)ViewBlocks.ApiName(d), days.GetDayName(d)))),
                ViewBlocks.Text(Text(TextKeys.OtherScheduleSlots, new Dictionary<string, object?> { ["count"] = block.Entries.Count, ["n"] = block.Entries.Count }), "secondary"),
                OtherBlocks.Stack("horizontal", buttons),
            ]));
        }

        var children = new List<Block>
        {
            rows.Count > 0
                ? OtherBlocks.List("sortableList", rows) with { Props = ValueMap.Of(("label", Text(TextKeys.OtherScheduleTitle))) }
                : ViewBlocks.Text(Text(TextKeys.OtherScheduleEmpty), "secondary"),
            pages.Button(Text(TextKeys.OtherScheduleSlotsInWeb), "/" + RouteOf(id), "secondary"),
        };
        var form = OtherBlocks.Form(children, stored,
            OtherBlocks.Submit("replaceChannelSchedule", "PUT", url, new ToastThen { Text = Text(TextKeys.OtherScheduleSaved) }),
            Text(TextKeys.OtherScheduleSave));

        return request.Document(Text(TextKeys.OtherScheduleTitleOf, new Dictionary<string, object?> { ["name"] = channel.Name }), ViewKind.Form,
            [ViewBlocks.Section(ScheduleSection, form, staleOn: [$"{ClientEventTypes.Channel}:{id}"])]);
    }
}
