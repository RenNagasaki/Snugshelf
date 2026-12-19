namespace Snugshelf.Addons.Abstractions.Views;

/// <summary>
/// A drawable node (VIEWS.md 4.3): <c>type</c> and <c>v</c> name a catalogue entry; list blocks take an
/// <see cref="Item"/> template drawn once per entry. A <c>form</c> block carries its fields as <see cref="Children"/>,
/// the current values as the prop <c>values</c> and its submit as <see cref="Action"/> (<see cref="FormBlocks"/>).
/// </summary>
public sealed record Block
{
    public required string Type
    {
        get;
        init
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            field = value;
        }
    }

    /// <summary>The block version, 1 or higher.</summary>
    public required int V
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    }

    public ValueMap? Props { get; init; }

    public IReadOnlyList<Block>? Children { get; init; }

    public Block? Item { get; init; }

    public ViewAction? Action { get; init; }

    public BlockA11y? A11y { get; init; }
}

/// <summary>
/// Accessibility of a block (VIEWS.md 4.7): <see cref="Label"/> is the accessible name (server text) and required on every
/// actionable or icon-only block; an image has a label or is <see cref="Decorative"/>.
/// </summary>
public sealed record BlockA11y
{
    public string? Label { get; init; }

    public string? Role { get; init; }

    public string? Hint { get; init; }

    public bool? Decorative { get; init; }
}
