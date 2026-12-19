using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Snugshelf.Core.Entities;

namespace Snugshelf.Import.Runs;

/// <summary>
/// Form von <c>ImportRun.Report</c> (JSON, vollständig gespeichert) und der Ausgaben: JSON-Antwort gekürzt auf
/// <see cref="ImportRunReport.MaxUnmatchedInResponse"/>, CSV mit allen Zeilen (IMPORT „Ablauf“ 4, Review H-7, R-M7).
/// </summary>
public static class ImportRunReports
{
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static string Write(ImportRunReport report) => JsonSerializer.Serialize(report, Json);

    /// <summary>Gespeicherter Bericht, <c>null</c> bei einem Lauf ohne Bericht (gescheitert vor dem Lesen, <c>{}</c>).</summary>
    public static ImportRunReport? Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Trim() == "{}")
            return null;
        try
        {
            var report = JsonSerializer.Deserialize<ImportRunReport>(json, Json);
            // Berichte vor D100 haben keine Namen.
            return report?.Users is null ? null : report with { AccountNames = report.AccountNames ?? new Dictionary<string, string>() };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Namen der Accounts für den Bericht (D100), bei doppeltem Schlüssel der erste.</summary>
    public static Dictionary<string, string> AccountNames(IEnumerable<Snugshelf.Core.Import.SourceAccount> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var account in accounts)
            names.TryAdd(account.Key, account.Name);
        return names;
    }

    /// <summary>Für die JSON-Antwort: höchstens <see cref="ImportRunReport.MaxUnmatchedInResponse"/> ungematchte Quell-Items.</summary>
    public static ImportRunReport Truncate(ImportRunReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.UnmatchedItems.Count <= ImportRunReport.MaxUnmatchedInResponse
            ? report
            : report with { UnmatchedItems = [.. report.UnmatchedItems.Take(ImportRunReport.MaxUnmatchedInResponse)], UnmatchedItemsTruncated = true };
    }

    public static ImportRunView View(ImportRun run, bool withReport)
    {
        ArgumentNullException.ThrowIfNull(run);
        var report = withReport && Read(run.Report) is { } r ? Truncate(r) : null;
        return new ImportRunView(run.Id, run.ImportSourceId, run.JobId, run.Trigger, run.DryRun, run.Status, run.StartedAt, run.FinishedAt, report);
    }

    private static readonly string[] Header =
    [
        "row", "sourceAccountKey", "userId", "sourceLibraryKey", "libraryId", "items", "imported", "unchanged", "unmatched",
        "conflicts", "plays", "parkedPlays", "unmatchedRatio", "sourceItemKey", "kind", "title", "year", "status", "reason", "candidates",
        "sourceAccountName", "sourceLibraryName",
    ];

    /// <summary>
    /// CSV (RFC 4180, Komma, CRLF): eine Zeile je Zähler-Gruppe (<c>summary</c>, <c>user</c>, <c>library</c>) und je ungematchtem
    /// Quell-Item (<c>unmatched</c>). Zellen, die mit <c>= + - @</c> beginnen, bekommen ein <c>'</c> davor (Formel-Injektion).
    /// </summary>
    public static string Csv(ImportRun run, ImportRunReport? report)
    {
        ArgumentNullException.ThrowIfNull(run);
        var csv = new StringBuilder();
        Line(csv, Header);
        if (report is null)
            return csv.ToString();
        var libraryNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var library in report.Libraries)
        {
            if (library.SourceLibraryName is { } name)
                libraryNames.TryAdd(library.SourceLibraryKey, name);
        }
        Line(csv, ["summary", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", run.Status.ToString(),
            $"baselineSet={Bool(report.BaselineSet)};baselineNeedsConfirmation={Bool(report.BaselineNeedsConfirmation)};sourceResetSuspected={Bool(report.SourceResetSuspected)};playsWithoutSourceItem={Num(report.PlaysWithoutSourceItem)};missingSourceItems={Num(report.MissingSourceItems)};accountsWithReadGaps={string.Join(' ', report.AccountsWithReadGaps)};accountsUnavailable={string.Join(' ', report.AccountsUnavailable)}",
            "", "", ""]);
        foreach (var user in report.Users)
        {
            Line(csv, ["user", user.SourceAccountKey, user.UserId.ToString(), "", "", "", Num(user.Imported), Num(user.Unchanged),
                Num(user.Unmatched), Num(user.Conflicts), Num(user.Plays), Num(user.ParkedPlays), "", "", "", "", "", "", "", "",
                report.AccountNames.GetValueOrDefault(user.SourceAccountKey) ?? "", ""]);
        }
        foreach (var library in report.Libraries)
        {
            Line(csv, ["library", "", "", library.SourceLibraryKey, library.LibraryId?.ToString() ?? "", Num(library.Items), "", "",
                Num(library.Unmatched), Num(library.Conflicts), "", "", library.UnmatchedRatio.ToString("0.####", CultureInfo.InvariantCulture),
                "", "", "", "", "", "", "", "", library.SourceLibraryName ?? ""]);
        }
        foreach (var item in report.UnmatchedItems)
        {
            Line(csv, ["unmatched", "", "", item.SourceLibraryKey, "", "", "", "", "", "", "", "", "", item.SourceItemKey,
                item.Kind.ToString(), item.Title ?? "", item.Year?.ToString(CultureInfo.InvariantCulture) ?? "", item.Status.ToString(),
                item.Reason, string.Join(' ', item.Candidates), "", libraryNames.GetValueOrDefault(item.SourceLibraryKey) ?? ""]);
        }
        return csv.ToString();
    }

    private static string Num(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Bool(bool value) => value ? "true" : "false";

    private static void Line(StringBuilder csv, IReadOnlyList<string> cells)
    {
        for (var i = 0; i < cells.Count; i++)
        {
            if (i > 0)
                csv.Append(',');
            csv.Append(Cell(cells[i]));
        }
        csv.Append("\r\n");
    }

    internal static string Cell(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;
        return value.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    /// <summary>Grund für <see cref="ImportRunUnmatchedItem.Reason"/>.</summary>
    public static string ReasonOf(ImportMatchStatus status, int candidates) =>
        status == ImportMatchStatus.Unmatched ? "noMatch" : candidates > 1 ? "multiple" : "orderingMismatch";
}
