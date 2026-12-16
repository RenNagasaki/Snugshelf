using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// The rows of a <c>sortableList</c> over an ordered list the server stores as a whole (home shelves, sidebar order,
/// schedule blocks): every move button calls the replacing operation with the complete new list as its body, so the
/// client needs no list logic of its own.
/// </summary>
internal static class SortableRows
{
    /// <summary>
    /// <paramref name="order"/> with the entry at <paramref name="index"/> moved by <paramref name="offset"/>, or
    /// <c>null</c> when the move leaves the list.
    /// </summary>
    public static IReadOnlyList<T>? Moved<T>(IReadOnlyList<T> order, int index, int offset)
    {
        ArgumentNullException.ThrowIfNull(order);
        var target = index + offset;
        if (index < 0 || index >= order.Count || target < 0 || target >= order.Count)
            return null;
        var copy = order.ToList();
        (copy[index], copy[target]) = (copy[target], copy[index]);
        return copy;
    }

    /// <summary>"Move up" and "Move down" buttons for the entry at <paramref name="index"/>; <paramref name="call"/> builds the call for a new list.</summary>
    public static IEnumerable<Block> MoveButtons<T>(IServerTexts texts, string language, string label, IReadOnlyList<T> order, int index,
        Func<IReadOnlyList<T>, CallAction> call)
    {
        var arguments = new Dictionary<string, object?> { ["label"] = label };
        if (Moved(order, index, -1) is { } up)
            yield return Move(texts.Format(language, TextKeys.OtherMoveUp, arguments), call(up));
        if (Moved(order, index, 1) is { } down)
            yield return Move(texts.Format(language, TextKeys.OtherMoveDown, arguments), call(down));
    }

    private static Block Move(string label, CallAction call) => ViewBlocks.Button(label, call, style: "plain");

    public static JsonArray Array<T>(IEnumerable<T> values, Func<T, JsonNode?> node) => new([.. values.Select(node)]);
}
