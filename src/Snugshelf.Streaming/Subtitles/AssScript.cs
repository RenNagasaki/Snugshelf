namespace Snugshelf.Streaming.Subtitles;

/// <summary>A section of an ASS script: <see cref="Name"/> without brackets (<c>Script Info</c>), its lines after the header.</summary>
public sealed record AssSection(string Name, IReadOnlyList<string> Lines);

/// <summary>An event line of the <c>[Events]</c> section: kind (<c>Dialogue</c>, <c>Comment</c>) and its fields.</summary>
public sealed record AssEvent(string Kind, IReadOnlyList<string> Fields);

/// <summary>
/// Line-based view of an ASS/SSA script for the typesetting flag and the multi-part merge (D134). Lines before the
/// first section header are ignored, <c>\r\n</c> counts as <c>\n</c>.
/// </summary>
public sealed class AssScript
{
    public const string ScriptInfo = "Script Info";
    public const string Events = "Events";
    public const string Fonts = "Fonts";
    public const string Graphics = "Graphics";

    private static readonly string[] DefaultEventFormat = ["Layer", "Start", "End", "Style", "Name", "MarginL", "MarginR", "MarginV", "Effect", "Text"];

    private AssScript(IReadOnlyList<AssSection> sections) => Sections = sections;

    public IReadOnlyList<AssSection> Sections { get; }

    public static AssScript Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sections = new List<AssSection>();
        string? name = null;
        List<string> lines = [];
        foreach (var raw in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var trimmed = line.Trim();
            if (IsHeader(trimmed))
            {
                if (name is not null)
                    sections.Add(new AssSection(name, lines));
                name = trimmed[1..^1];
                lines = [];
            }
            else if (name is not null)
            {
                lines.Add(line);
            }
        }
        if (name is not null)
            sections.Add(new AssSection(name, lines));
        return new AssScript(sections);
    }

    // Data lines of [Fonts]/[Graphics] are uuencoded (characters 33 to 96, no lowercase letters) and may start with '['.
    private static bool IsHeader(string line) =>
        line.Length > 2 && line[0] == '[' && line[^1] == ']' && line[1..^1].Any(c => c is < '!' or > '`');

    public AssSection? Section(string name) =>
        Sections.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The styles section (<c>V4+ Styles</c> for ASS, <c>V4 Styles</c> for SSA).</summary>
    public AssSection? Styles =>
        Sections.FirstOrDefault(s => s.Name.EndsWith("Styles", StringComparison.OrdinalIgnoreCase) && s.Name.StartsWith('V'));

    /// <summary>Value of <paramref name="key"/> in <c>[Script Info]</c> (trimmed), <c>null</c> when missing.</summary>
    public string? Info(string key)
    {
        foreach (var line in Section(ScriptInfo)?.Lines ?? [])
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0 && string.Equals(line[..colon].Trim(), key, StringComparison.OrdinalIgnoreCase))
                return line[(colon + 1)..].Trim();
        }
        return null;
    }

    /// <summary>Field names of the <c>Format:</c> line in <c>[Events]</c>, the ASS default when missing.</summary>
    public IReadOnlyList<string> EventFormat =>
        Section(Events)?.Lines.FirstOrDefault(l => l.StartsWith("Format:", StringComparison.OrdinalIgnoreCase)) is { } format
            ? [.. format["Format:".Length..].Split(',').Select(f => f.Trim())]
            : DefaultEventFormat;

    /// <summary>
    /// Splits an event line (<c>Dialogue: 0,0:00:01.00,...</c>) into kind and fields; the last field (text) keeps its
    /// commas. <c>null</c> for lines that are not events.
    /// </summary>
    public static AssEvent? ParseEvent(string line, int fieldCount)
    {
        ArgumentNullException.ThrowIfNull(line);
        var colon = line.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
            return null;
        var kind = line[..colon].Trim();
        if (!kind.Equals("Dialogue", StringComparison.OrdinalIgnoreCase) && !kind.Equals("Comment", StringComparison.OrdinalIgnoreCase))
            return null;
        var fields = line[(colon + 1)..].TrimStart().Split(',', Math.Max(1, fieldCount));
        return new AssEvent(kind, fields);
    }

    /// <summary>Text fields of every <c>Dialogue:</c> line.</summary>
    public IReadOnlyList<string> DialogueTexts()
    {
        var format = EventFormat;
        var text = IndexOf(format, "Text");
        var result = new List<string>();
        foreach (var line in Section(Events)?.Lines ?? [])
        {
            if (ParseEvent(line, format.Count) is { Kind: var kind } entry && kind.Equals("Dialogue", StringComparison.OrdinalIgnoreCase))
                result.Add(text >= 0 && text < entry.Fields.Count ? entry.Fields[text] : string.Empty);
        }
        return result;
    }

    public static int IndexOf(IReadOnlyList<string> format, string field)
    {
        ArgumentNullException.ThrowIfNull(format);
        for (var i = 0; i < format.Count; i++)
        {
            if (string.Equals(format[i], field, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }
}
