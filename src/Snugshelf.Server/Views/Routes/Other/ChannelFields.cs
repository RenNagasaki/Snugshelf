using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>The fields of the channel forms (new channel, channel editor) with the option values the operations take.</summary>
internal static class ChannelFields
{
    public static Block Visibility(IServerTexts texts, string language) =>
        OtherBlocks.Field("select", "visibility", texts.Format(language, TextKeys.OtherChannelVisibility), options:
        [
            (ViewBlocks.ApiName(ChannelVisibility.Private), texts.Format(language, TextKeys.OtherChannelVisibilityPrivate)),
            (ViewBlocks.ApiName(ChannelVisibility.AllUsers), texts.Format(language, TextKeys.OtherChannelVisibilityAllUsers)),
            (ViewBlocks.ApiName(ChannelVisibility.Selected), texts.Format(language, TextKeys.OtherChannelVisibilitySelected)),
        ]);

    public static Block Playback(IServerTexts texts, string language) =>
        OtherBlocks.Field("select", "playback", texts.Format(language, TextKeys.OtherChannelPlayback), options:
        [
            (ViewBlocks.ApiName(ChannelPlayback.Default), texts.Format(language, TextKeys.OtherChannelPlaybackDefault)),
            (ViewBlocks.ApiName(ChannelPlayback.ClientStitching), texts.Format(language, TextKeys.OtherChannelPlaybackClientStitching)),
            (ViewBlocks.ApiName(ChannelPlayback.LiveHls), texts.Format(language, TextKeys.OtherChannelPlaybackLiveHls)),
        ]);

    public static Block SubtitleRule(IServerTexts texts, string language) =>
        OtherBlocks.Field("select", "subtitleRule", texts.Format(language, TextKeys.OtherChannelSubtitleRule), options:
        [
            (ViewBlocks.ApiName(ChannelSubtitleRule.Off), texts.Format(language, TextKeys.OtherChannelSubtitleRuleOff)),
            (ViewBlocks.ApiName(ChannelSubtitleRule.Forced), texts.Format(language, TextKeys.OtherChannelSubtitleRuleForced)),
            (ViewBlocks.ApiName(ChannelSubtitleRule.Language), texts.Format(language, TextKeys.OtherChannelSubtitleRuleLanguage)),
        ]);

    public static Block LogoPosition(IServerTexts texts, string language) =>
        OtherBlocks.Field("select", "logoPosition", texts.Format(language, TextKeys.OtherChannelLogoPosition), options:
        [
            (ViewBlocks.ApiName(Core.Entities.LogoPosition.TopLeft), texts.Format(language, TextKeys.OtherChannelLogoTopLeft)),
            (ViewBlocks.ApiName(Core.Entities.LogoPosition.TopRight), texts.Format(language, TextKeys.OtherChannelLogoTopRight)),
            (ViewBlocks.ApiName(Core.Entities.LogoPosition.BottomLeft), texts.Format(language, TextKeys.OtherChannelLogoBottomLeft)),
            (ViewBlocks.ApiName(Core.Entities.LogoPosition.BottomRight), texts.Format(language, TextKeys.OtherChannelLogoBottomRight)),
        ]);

    public static Block LogoMode(IServerTexts texts, string language) =>
        OtherBlocks.Field("select", "logoMode", texts.Format(language, TextKeys.OtherChannelLogoMode), options:
        [
            (ViewBlocks.ApiName(Core.Entities.LogoMode.Always), texts.Format(language, TextKeys.OtherChannelLogoModeAlways)),
            (ViewBlocks.ApiName(Core.Entities.LogoMode.Intermittent), texts.Format(language, TextKeys.OtherChannelLogoModeIntermittent)),
        ]);

    /// <summary>A profile choice; <paramref name="none"/> adds a "none" option first (the optional low profile).</summary>
    public static Block Profile(string name, string label, IReadOnlyList<LiveTvProfileView> profiles, string? none) =>
        OtherBlocks.Field("select", name, label, options:
        [
            .. none is null ? [] : new (string?, string)[] { (null, none) },
            .. profiles.Select(p => ((string?)p.Key, $"{p.Key} ({p.Height}p)")),
        ]);
}
