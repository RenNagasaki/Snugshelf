using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Core.LiveTv;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>livetv/channels/{id}</c> (VIEWS.md 8.2, kind <c>form</c>): the channel editor with name, number, description,
/// audience, playback, profiles, time zone, languages and logo placement, submitted to <c>updateChannel</c> with the
/// channel's <c>version</c> in the values; then reset (<c>resetChannel</c>), remove the logo (<c>deleteChannelLogo</c>)
/// and the schedule. Only for users who may edit the channel (its owner, an admin); everyone else gets 404, also for a
/// channel they can watch. A new logo is an upload and stays in the WebUI. Sources: <c>getChannel</c>,
/// <c>getLiveTvOptions</c>, <c>listLiveTvEditorUsers</c>; stale on <c>channel:{id}</c>.
/// </summary>
public sealed class ChannelEditorViewRoute(ILiveTvChannels channels, IServerTexts texts) : IViewRoute
{
    public const string FormSection = "channel";
    public const string MoreSection = "more";

    public string Pattern => "livetv/channels/{id:guid}";

    public static string RouteOf(Guid channelId) => $"livetv/channels/{channelId}";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var id = request.Id();
        var result = await channels.GetAsync(request.Viewer, id, cancellationToken).ConfigureAwait(false);
        if (result.Value is not { CanEdit: true } channel)
            return null;
        var options = await channels.OptionsAsync(request.Viewer, cancellationToken).ConfigureAwait(false);
        var editors = await channels.EditorUsersAsync(request.Viewer, cancellationToken).ConfigureAwait(false);
        var language = request.Language;
        string Text(string key, IReadOnlyDictionary<string, object?>? arguments = null) => texts.Format(language, key, arguments);
        var name = new Dictionary<string, object?> { ["name"] = channel.Name };
        var languages = SettingsPlaybackViewRoute.LanguageOptions(Text(TextKeys.OtherChannelLanguageNone));

        var fields = new List<Block>
        {
            OtherBlocks.Field("textField", "name", Text(TextKeys.OtherChannelName), required: true, maxLength: 200),
            OtherBlocks.Field("textField", "number", Text(TextKeys.OtherChannelNumber), extra: ValueMap.Of(("keyboard", "number"))),
            OtherBlocks.Field("textField", "description", Text(TextKeys.OtherChannelDescription), extra: ValueMap.Of(("multiline", true))),
            ChannelFields.Visibility(texts, language),
        };
        if (editors.Value is { Count: > 0 } users)
        {
            fields.Add(OtherBlocks.Field("multiSelect", "memberIds", Text(TextKeys.OtherChannelMembers), help: Text(TextKeys.OtherChannelMembersHelp),
                options: users.Select(u => ((string?)u.Id.ToString(), u.Name))));
        }
        fields.Add(ChannelFields.Playback(texts, language));
        if (options.Profiles.Count > 0)
        {
            fields.Add(ChannelFields.Profile("profileKey", Text(TextKeys.OtherChannelProfile), options.Profiles, null));
            fields.Add(ChannelFields.Profile("lowProfileKey", Text(TextKeys.OtherChannelLowProfile), options.Profiles, Text(TextKeys.OtherChannelLanguageNone)));
        }
        fields.Add(OtherBlocks.Field("textField", "timeZone", Text(TextKeys.OtherChannelTimeZone), help: Text(TextKeys.OtherChannelTimeZoneHelp)));
        fields.Add(OtherBlocks.Field("languagePicker", "audioLanguage", Text(TextKeys.OtherChannelAudioLanguage), options: languages));
        fields.Add(ChannelFields.SubtitleRule(texts, language));
        fields.Add(OtherBlocks.Field("languagePicker", "subtitleLanguage", Text(TextKeys.OtherChannelSubtitleLanguage), options: languages));
        fields.Add(ChannelFields.LogoPosition(texts, language));
        fields.Add(ChannelFields.LogoMode(texts, language));

        var form = OtherBlocks.Form(fields, Values(channel),
            OtherBlocks.Submit("updateChannel", "PATCH", $"channels/{channel.Id}", new ToastThen { Text = Text(TextKeys.OtherSaved) }),
            Text(TextKeys.OtherChannelEdit, name));

        var more = new List<Block>
        {
            ViewBlocks.Button(Text(TextKeys.OtherChannelSchedule, name), new NavigateAction { Route = ChannelScheduleViewRoute.RouteOf(channel.Id) }, style: "secondary"),
            ViewBlocks.Button(Text(TextKeys.OtherChannelReset),
                OtherBlocks.Call("resetChannel", "POST", $"channels/{channel.Id}/reset", then: new ToastThen { Text = Text(TextKeys.OtherChannelResetDone) },
                    confirm: OtherBlocks.Destructive(Text(TextKeys.OtherChannelReset), Text(TextKeys.OtherChannelReset), Text(TextKeys.OtherChannelResetText))),
                style: "secondary"),
        };
        if (channel.LogoUrl is not null)
        {
            more.Add(ViewBlocks.Button(Text(TextKeys.OtherChannelLogoRemove),
                OtherBlocks.Call("deleteChannelLogo", "DELETE", $"channels/{channel.Id}/logo", then: OtherBlocks.Refresh(FormSection),
                    confirm: OtherBlocks.Destructive(Text(TextKeys.OtherChannelLogoRemove), Text(TextKeys.OtherChannelLogoRemove))),
                style: "destructive"));
        }

        string[] stale = [$"{ClientEventTypes.Channel}:{channel.Id}"];
        return request.Document(channel.Name, ViewKind.Form,
        [
            ViewBlocks.Section(FormSection, form, staleOn: stale, focus: SectionFocus.Initial),
            ViewBlocks.Section(MoreSection, OtherBlocks.Stack("horizontal", more), staleOn: stale),
        ]);
    }

    /// <summary>The <c>updateChannel</c> body of the channel as it is (every field set, so an untouched field stays).</summary>
    internal static JsonObject Values(ChannelView channel) =>
        new()
        {
            ["version"] = channel.Version,
            ["name"] = channel.Name,
            ["number"] = channel.Number,
            ["description"] = channel.Description,
            ["visibility"] = ViewBlocks.ApiName(channel.Visibility),
            ["memberIds"] = OtherBlocks.Strings(channel.MemberIds.Select(m => m.ToString())),
            ["playback"] = ViewBlocks.ApiName(channel.Playback),
            ["profileKey"] = channel.ProfileKey,
            ["lowProfileKey"] = channel.LowProfileKey,
            ["timeZone"] = channel.TimeZone,
            ["audioLanguage"] = channel.AudioLanguage,
            ["subtitleRule"] = ViewBlocks.ApiName(channel.SubtitleRule),
            ["subtitleLanguage"] = channel.SubtitleLanguage,
            ["logoPosition"] = ViewBlocks.ApiName(channel.LogoPosition),
            ["logoMode"] = ViewBlocks.ApiName(channel.LogoMode),
        };
}
