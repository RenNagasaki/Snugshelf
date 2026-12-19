using System.Globalization;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Users;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>settings/playback</c> (VIEWS.md 8.3, D133): audio language, subtitles, subtitle language, maximum quality and
/// theme music as one form, submitted to <c>updateOwnUser</c>. The form's values carry the stored
/// <c>ambientBackdrop</c> too, so saving here never changes it. Sources: <c>getOwnUser</c>, <c>listPlaybackLanguages</c>.
/// </summary>
public sealed class SettingsPlaybackViewRoute(UserAdminService users, IServerTexts texts) : IViewRoute
{
    public const string Key = "playback";
    public const string FormSection = "form";

    public string Pattern => "settings/playback";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await users.GetOwnAsync(request.UserId, request.Viewer, cancellationToken).ConfigureAwait(false) is not { } user)
            return null;
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);
        var prefs = user.PlaybackPrefs ?? new PlaybackPrefs();

        var languages = LanguageOptions(Text(TextKeys.OtherPlaybackOriginal));
        IEnumerable<(string?, string)> Modes() =>
        [
            (null, Text(TextKeys.OtherPlaybackDefault)),
            (ViewBlocks.ApiName(SubtitleMode.Off), Text(TextKeys.OtherPlaybackModeOff)),
            (ViewBlocks.ApiName(SubtitleMode.Forced), Text(TextKeys.OtherPlaybackModeForced)),
            (ViewBlocks.ApiName(SubtitleMode.Always), Text(TextKeys.OtherPlaybackModeAlways)),
            (ViewBlocks.ApiName(SubtitleMode.ForeignAudio), Text(TextKeys.OtherPlaybackModeForeignAudio)),
        ];
        var qualities = new List<(string?, string)> { (null, Text(TextKeys.OtherPlaybackDefault)) };
        qualities.AddRange(MaxQualities.All.Select(q => ((string?)q, q == MaxQualities.Original ? Text(TextKeys.OtherPlaybackOriginal) : q)));

        var form = OtherBlocks.Form(
            [
                OtherBlocks.Field("languagePicker", "playbackPrefs.audioLang", Text(TextKeys.OtherPlaybackAudioLanguage), options: languages),
                OtherBlocks.Field("select", "playbackPrefs.subtitleMode", Text(TextKeys.OtherPlaybackSubtitleMode), options: Modes()),
                OtherBlocks.Field("languagePicker", "playbackPrefs.subtitleLang", Text(TextKeys.OtherPlaybackSubtitleLanguage), options: languages),
                OtherBlocks.Field("select", "playbackPrefs.maxQuality", Text(TextKeys.OtherPlaybackMaxQuality), options: qualities),
                OtherBlocks.Field("toggle", "themeMusic", Text(TextKeys.OtherPlaybackThemeMusic)),
            ],
            new JsonObject
            {
                ["playbackPrefs"] = new JsonObject
                {
                    ["audioLang"] = prefs.AudioLang,
                    ["subtitleMode"] = prefs.SubtitleMode is { } mode ? ViewBlocks.ApiName(mode) : null,
                    ["subtitleLang"] = prefs.SubtitleLang,
                    ["maxQuality"] = prefs.MaxQuality,
                },
                ["themeMusic"] = user.ThemeMusic ?? true,
                ["ambientBackdrop"] = user.AmbientBackdrop,
            },
            OtherBlocks.Submit("updateOwnUser", "PUT", "users/me", new ToastThen { Text = Text(TextKeys.OtherSaved) }),
            Text(TextKeys.OtherSettingsTabPlayback));

        return SettingsTabs.Document(request, texts, Key,
        [
            ViewBlocks.Section(FormSection, OtherBlocks.Stack("vertical", [ViewBlocks.Text(Text(TextKeys.OtherPlaybackLead), "secondary"), form])),
        ]);
    }

    /// <summary>The playback languages by their own name (<c>Deutsch</c>, <c>English</c>), "none" first.</summary>
    internal static IReadOnlyList<(string? Value, string Label)> LanguageOptions(string none) =>
        [(null, none), .. PlaybackLanguages.Known.Select(l => ((string?)l.Code, NativeName(l.Bcp47) ?? l.Code))];

    private static string? NativeName(string bcp47)
    {
        try
        {
            var name = CultureInfo.GetCultureInfo(bcp47).NativeName;
            return string.IsNullOrWhiteSpace(name) || name == bcp47 ? null : char.ToUpper(name[0], CultureInfo.InvariantCulture) + name[1..];
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }
}
