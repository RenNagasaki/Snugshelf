using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Snugshelf.Addons.Abstractions.LibraryTypes;

namespace Snugshelf.Addons.Fixtures.Library;

/// <summary>
/// The library type <c>books</c>: <c>&lt;Series&gt;/Volume NN/NN Title.pdf</c> is a book of a volume of a series,
/// <c>Title.pdf</c> at the top a booklet. <c>&lt;Series&gt;/NN Title.pdf</c> (no volume) gives series &gt; book, a chain
/// the host must refuse as a scan error of that file. The library setting <c>shelfColor</c> is a text of at most 20. Its
/// libraries use <c>bookdb</c> unless they list their own metadata providers; no content kind, so no *arr mapping, and the
/// Stoebern tab shows the <c>library</c> lists of <c>bookdb</c> (<c>new-books</c>) through the provider list.
/// </summary>
public sealed partial class BooksLibraryType : ILibraryType
{
    public const string Name = "books";
    public const string ShelfColor = "shelfColor";
    public const int MaxShelfColorLength = 20;
    public const string ShelfColorInvalid = "shelf_color_invalid";

    public static readonly KindDescriptor Series = new(BooksKinds.Series, KindRole.Series, KindFlags.Listed);
    public static readonly KindDescriptor Volume = new(BooksKinds.Volume, KindRole.SeriesGroup, KindFlags.Listed);
    public static readonly KindDescriptor Book = new(BooksKinds.Book, KindRole.SeriesEntry, KindFlags.Progress | KindFlags.Listed, engine: Engines.PageReader);
    public static readonly KindDescriptor Booklet = new(BooksKinds.Booklet, KindRole.Standalone, KindFlags.Progress | KindFlags.Listed, engine: Engines.PageReader);

    string ILibraryType.Name => Name;

    public IReadOnlyList<KindDescriptor> Kinds { get; } = [Series, Volume, Book, Booklet];

    public bool HasFolders => true;

    public bool HasItems => true;

    public IReadOnlyList<string> DefaultMetadataProviders { get; } = [BookDb.ProviderId];

    [GeneratedRegex("^Volume (?<n>[0-9]{1,3})$", RegexOptions.CultureInvariant)]
    private static partial Regex VolumeFolder();

    [GeneratedRegex("^(?<n>[0-9]{1,3}) (?<title>.+)\\.pdf$", RegexOptions.CultureInvariant)]
    private static partial Regex NumberedBook();

    public ParsedPath? ParsePath(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        if (!relativePath.EndsWith(".pdf", StringComparison.Ordinal))
            return null;
        var parts = relativePath.Split('/');
        switch (parts.Length)
        {
            case 1:
                return new ParsedPath([new ParsedLevel(BooksKinds.Booklet, parts[0][..^4])], parts[0]);
            case 2 when NumberedBook().Match(parts[1]) is { Success: true } book:
                return new ParsedPath(
                    [new ParsedLevel(BooksKinds.Series, parts[0]), new ParsedLevel(BooksKinds.Book, book.Groups["title"].Value, indexNumber: Number(book))],
                    parts[0]);
            case 3 when VolumeFolder().Match(parts[1]) is { Success: true } volume && NumberedBook().Match(parts[2]) is { Success: true } book:
                var volumeNumber = Number(volume);
                return new ParsedPath(
                [
                    new ParsedLevel(BooksKinds.Series, parts[0]),
                    new ParsedLevel(BooksKinds.Volume, parts[1], indexNumber: volumeNumber),
                    new ParsedLevel(BooksKinds.Book, book.Groups["title"].Value, indexNumber: Number(book), parentIndexNumber: volumeNumber),
                ], parts[0]);
            default:
                return null;
        }
    }

    private static int Number(Match match) => int.Parse(match.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture);

    public SettingsImpact LibrarySettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

    public SettingsImpact ItemSettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

    public SettingsProblem? ValidateLibrarySettings(JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.TryGetPropertyValue(ShelfColor, out var value) || value is null)
            return null;
        return value is JsonValue text && text.TryGetValue<string>(out var color) && color.Length <= MaxShelfColorLength
            ? null
            : new SettingsProblem(ShelfColorInvalid, ShelfColor, $"{ShelfColor} is a text of at most {MaxShelfColorLength} characters.");
    }

    public SettingsProblem? ValidateItemSettings(string kind, JsonObject settings) => null;
}

/// <summary>The item kinds of <see cref="BooksLibraryType"/>.</summary>
public static class BooksKinds
{
    public const string Series = "book-series";
    public const string Volume = "book-volume";
    public const string Book = "book";
    public const string Booklet = "booklet";
}
