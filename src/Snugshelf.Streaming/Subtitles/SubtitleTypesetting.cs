using System.Text;
using System.Text.RegularExpressions;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;

namespace Snugshelf.Streaming.Subtitles;

/// <summary>Result of <see cref="SubtitleTypesetting.Classify"/>.</summary>
public enum TypesettingKind
{
    /// <summary>Plain dialogue: the WebVTT overlay shows it as authored.</summary>
    Plain,

    /// <summary>Needs libass.</summary>
    Typeset,

    /// <summary>Needs libass, but has letters the default font of the renderer lacks: typeset only with font attachments.</summary>
    TypesetWithFonts,
}

/// <summary>
/// Typesetting flag of a text subtitle track (D134), derived from the source codec and the converted ASS. A track is
/// typeset when its source is ASS/SSA or an override block holds a tag other than <c>\b</c>, <c>\i</c>, <c>\u</c>,
/// <c>\s</c> (with <c>0</c>, <c>1</c> or nothing). Coverage rule: without font attachments and without a <c>[Fonts]</c>
/// section, dialogue with a letter outside Latin, Greek and Cyrillic stays plain (the default font of JASSUB covers only
/// those, the WebVTT overlay has the browser's font fallback). A track without dialogue is plain.
/// </summary>
public static partial class SubtitleTypesetting
{
    public static bool IsTypeset(string? sourceCodec, string ass, bool versionHasFonts) => IsTypeset(Classify(sourceCodec, ass), versionHasFonts);

    public static bool IsTypeset(TypesettingKind kind, bool versionHasFonts) => kind switch
    {
        TypesettingKind.Typeset => true,
        TypesettingKind.TypesetWithFonts => versionHasFonts,
        _ => false,
    };

    public static TypesettingKind Classify(string? sourceCodec, string ass)
    {
        var script = AssScript.Parse(ass);
        var texts = script.DialogueTexts();
        if (texts.Count == 0)
            return TypesettingKind.Plain;
        var assSource = MediaCodecNames.FromProbe(MediaStreamType.Subtitle, sourceCodec) == SubtitleFormats.Ass;
        if (!assSource && !texts.Any(HasStylingTag))
            return TypesettingKind.Plain;
        if (script.Section(AssScript.Fonts) is null && texts.Any(HasUncoveredLetter))
            return TypesettingKind.TypesetWithFonts;
        return TypesettingKind.Typeset;
    }

    private static bool HasStylingTag(string text)
    {
        foreach (Match block in OverrideBlock().Matches(text))
        {
            // The part before the first backslash is a comment, not a tag.
            foreach (var tag in block.Groups["body"].Value.Split('\\').Skip(1))
            {
                var trimmed = tag.Trim();
                if (trimmed.Length > 0 && !BasicTag().IsMatch(trimmed))
                    return true;
            }
        }
        return false;
    }

    private static bool HasUncoveredLetter(string text)
    {
        var visible = LineBreaks().Replace(OverrideBlock().Replace(text, string.Empty), " ");
        foreach (var rune in visible.EnumerateRunes())
        {
            if (Rune.IsLetter(rune) && !Covered(rune.Value))
                return true;
        }
        return false;
    }

    /// <summary>Latin, Greek and Cyrillic blocks including their extensions.</summary>
    private static bool Covered(int value) => value switch
    {
        < 0x0530 => true,
        >= 0x1C80 and <= 0x1C8F => true,
        >= 0x1D00 and <= 0x1DBF => true,
        >= 0x1E00 and <= 0x1FFF => true,
        >= 0x2C60 and <= 0x2C7F => true,
        >= 0x2DE0 and <= 0x2DFF => true,
        >= 0xA640 and <= 0xA69F => true,
        >= 0xA720 and <= 0xA7FF => true,
        >= 0xAB30 and <= 0xAB6F => true,
        >= 0xFB00 and <= 0xFB06 => true,
        _ => false,
    };

    [GeneratedRegex(@"\{(?<body>[^}]*)\}")]
    private static partial Regex OverrideBlock();

    [GeneratedRegex(@"^[bius][01]?$")]
    private static partial Regex BasicTag();

    [GeneratedRegex(@"\\[Nnh]")]
    private static partial Regex LineBreaks();
}
