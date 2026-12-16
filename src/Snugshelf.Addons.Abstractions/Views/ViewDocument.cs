using System.Text.Json.Serialization;

namespace Snugshelf.Addons.Abstractions.Views;

/// <summary>
/// One view (VIEWS.md 4.1). <see cref="Redirect"/> and <see cref="ViewAppearance.Backdrop"/> are always written, as
/// <c>null</c> when empty; with a redirect, <see cref="Sections"/> is empty.
/// </summary>
public sealed record ViewDocument
{
    public required int Format
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    }

    public required string Route { get; init => field = ActionValues.NonEmpty(value, nameof(Route)); }

    public string? Title { get; init; }

    public required string Lang { get; init => field = ActionValues.NonEmpty(value, nameof(Lang)); }

    public required ViewKind Kind { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Redirect { get; init; }

    public ViewAppearance Appearance { get; init => field = value ?? throw new ArgumentNullException(nameof(Appearance)); } = new();

    public IReadOnlyList<ViewSection> Sections { get; init => field = value ?? throw new ArgumentNullException(nameof(Sections)); } = [];

    public IReadOnlyList<Block> Toolbar { get; init => field = value ?? throw new ArgumentNullException(nameof(Toolbar)); } = [];
}

[JsonConverter(typeof(JsonStringEnumConverter<ViewKind>))]
public enum ViewKind
{
    /// <summary>A scrolling page.</summary>
    [JsonStringEnumMemberName("page")]
    Page,

    /// <summary>A page whose first section is a <c>tabs</c> block switching sub-routes.</summary>
    [JsonStringEnumMemberName("tabs")]
    Tabs,

    /// <summary>A settings form with one submit.</summary>
    [JsonStringEnumMemberName("form")]
    Form,

    /// <summary>Presented modally on top of the current view.</summary>
    [JsonStringEnumMemberName("sheet")]
    Sheet,
}

/// <summary>Values the client applies to the view: the accent (D116) and the backdrop image (D151).</summary>
public sealed record ViewAppearance
{
    public string? Accent { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public ViewImage? Backdrop { get; init; }
}

/// <summary>An image by its signed URL.</summary>
public sealed record ViewImage
{
    public required string Url { get; init => field = ActionValues.NonEmpty(value, nameof(Url)); }
}

/// <summary>
/// A part of a view with its own data, refresh and staleness (VIEWS.md 4.2). Without <see cref="Empty"/> a section
/// without entries is not sent.
/// </summary>
public sealed record ViewSection
{
    public required string Id { get; init => field = ActionValues.NonEmpty(value, nameof(Id)); }

    public string? Title { get; init; }

    public required Block Block { get; init => field = value ?? throw new ArgumentNullException(nameof(Block)); }

    public SectionData? Data { get; init; }

    /// <summary>Event selectors <c>&lt;type&gt;</c> or <c>&lt;type&gt;:&lt;scope id&gt;</c> (VIEWS.md 4.6).</summary>
    public IReadOnlyList<string>? StaleOn { get; init; }

    public Block? Empty { get; init; }

    public SectionA11y? A11y { get; init; }

    public SectionFocus? Focus { get; init; }
}

/// <summary>Accessibility of a section: the heading level of its title (the view title is level 1).</summary>
public sealed record SectionA11y
{
    public int? Heading { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter<SectionFocus>))]
public enum SectionFocus
{
    /// <summary>The section holds the element focused on arrival.</summary>
    [JsonStringEnumMemberName("initial")]
    Initial,
}
