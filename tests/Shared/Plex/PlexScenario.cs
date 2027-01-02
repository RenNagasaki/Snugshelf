using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Imports;

namespace Snugshelf.Tests.Shared.Plex;

/// <summary>
/// Der Fake-Server mit den drei Accounts der History (<c>real-anonymized/history-all-three-accounts.json</c>), der
/// synthetischen Bibliothek dazu (<c>accounts/library.json</c>), <c>/accounts</c>, <c>shared_servers</c> und
/// <c>/status/sessions</c>. Antworten je Token: Bibliotheken und eigener Zustand des Accounts. In jedes
/// Testprojekt eingebunden, das es braucht (verlinkte Datei), ohne Typen des Plex-Codes.
/// </summary>
public sealed class PlexScenario
{
    /// <summary>Key of the owner in <c>/accounts</c> and in the account map.</summary>
    public const string OwnerAccountKey = "1";

    public const string OwnerToken = "synthetic-owner-token-0001";
    public const string HomeToken = "synthetic-home-token-1001";
    public const string FriendToken = "synthetic-friend-token-1002";
    public const string MachineIdentifier = "8a65ef3e7f42e27a47b33e5aeb894562a5e40640";

    /// <summary>Wird an die History angehängt (z. B. ein Eintrag mit <c>viewType</c> 1).</summary>
    public List<JsonObject> ExtraHistory { get; } = [];

    public PlexFakeServer Server { get; } = new();

    /// <summary>The owner's connection as a source on the addon contract takes it.</summary>
    public ImportConnection ContractConnection { get; } = new(PlexFakeServer.Url, OwnerToken);

    private readonly JsonObject _library = (JsonObject)JsonNode.Parse(PlexFakeServer.Fixture("accounts", "library.json"))!;

    private static readonly Dictionary<string, string> AccountOfToken = new(StringComparer.Ordinal)
    {
        [OwnerToken] = "1",
        [HomeToken] = "1001",
        [FriendToken] = "1002",
    };

    /// <param name="realLibrary">
    /// Bibliotheken 1 (Filme) und 2 (Serien) mit den aufgezeichneten Antworten aus <c>real-anonymized/</c> statt der
    /// synthetischen (Ausstiegskriterium M3.5 „&lt; 2 % Ungematchte“, Review N-9). Die History der Fixture zeigt dann auf
    /// unbekannte <c>ratingKey</c>s (zählt als <c>PlaysWithoutSourceItem</c>).
    /// </param>
    public PlexScenario(bool realLibrary = false)
    {
        if (realLibrary)
        {
            foreach (var section in _library["sections"]!.AsArray().Select(x => x!.AsObject()))
            {
                var fixture = (string?)section["key"] switch
                {
                    "1" => "linux-movies-owner.json",
                    "2" => "linux-episodes-owner.json",
                    _ => null,
                };
                if (fixture is not null)
                    section["Metadata"] = JsonNode.Parse(PlexFakeServer.Fixture("real-anonymized", fixture))!["MediaContainer"]!["Metadata"]!.DeepClone();
            }
        }
        var s = Server;
        s.On("identity", PlexFakeServer.Fixture("fresh-servers", "a-identity-after-db-restore.json"));
        s.On("", """{"MediaContainer":{"size":0,"platform":"Linux","platformVersion":"6.1","version":"1.43.5.11079-b3b13e506"}}""");
        s.On(r => Mine(r) && r.Path == "accounts" ? Owner(r, PlexFakeServer.Fixture("accounts", "accounts.json")) : null);
        s.On(r => Mine(r) && r.Path == "status/sessions" ? Owner(r, PlexFakeServer.Fixture("accounts", "status-sessions.json")) : null);
        s.On(r => Mine(r) && r.Path == "library/sections" ? Ok(Sections(AccountOf(r)!)) : null);
        s.On(r => Mine(r) && r.Path.StartsWith("library/sections/", StringComparison.Ordinal) ? Section(r) : null);
        s.On(r => Mine(r) && r.Path.StartsWith("library/metadata/", StringComparison.Ordinal) ? Metadata(r) : null);
        s.On(r => Mine(r) && r.Path == "status/sessions/history/all" ? Owner(r, History(r)) : null);
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == $"api/servers/{MachineIdentifier}/shared_servers"
            ? r.Token == OwnerToken
                ? new PlexResponse(HttpStatusCode.OK, PlexFakeServer.Fixture("accounts", "shared-servers.xml"), "application/xml")
                : new PlexResponse(HttpStatusCode.Unauthorized, "")
            : null);
        // Zuletzt registriert = zuerst geprüft: unbekanntes Token → 401 vor jeder anderen Antwort.
        s.On(r => r.Host == PlexFakeServer.Url.Host && AccountOf(r) is null ? new PlexResponse(HttpStatusCode.Unauthorized, "") : null);
    }

    /// <summary>Alle History-Einträge der Fixture (vor Filtern).</summary>
    public static JsonArray AllHistory() =>
        (JsonArray)JsonNode.Parse(PlexFakeServer.Fixture("real-anonymized", "history-all-three-accounts.json"))!["MediaContainer"]!["Metadata"]!;

    private static bool Mine(PlexRequest r) => r.Host == PlexFakeServer.Url.Host;

    private static string? AccountOf(PlexRequest r) => r.Token is { } t ? AccountOfToken.GetValueOrDefault(t) : null;

    private static PlexResponse Ok(JsonNode body) => new(HttpStatusCode.OK, body.ToJsonString());

    private static PlexResponse Owner(PlexRequest r, string body) =>
        AccountOf(r) == "1" ? new PlexResponse(HttpStatusCode.OK, body) : new PlexResponse(HttpStatusCode.Forbidden, "");

    private static PlexResponse Owner(PlexRequest r, JsonNode body) => Owner(r, body.ToJsonString());

    private IEnumerable<JsonObject> SectionsOf(string account) =>
        _library["sections"]!.AsArray().Select(x => x!.AsObject())
            .Where(x => _library["visibleSections"]![account]!.AsArray().Any(v => (string?)v == (string?)x["key"]));

    private JsonObject Sections(string account) => Container(new JsonObject
    {
        ["Directory"] = new JsonArray([.. SectionsOf(account).Select(x => (JsonNode)new JsonObject
        {
            ["key"] = x["key"]!.DeepClone(),
            ["type"] = x["type"]!.DeepClone(),
            ["title"] = x["title"]!.DeepClone(),
            ["createdAt"] = x["createdAt"]!.DeepClone(),
        })]),
    });

    private PlexResponse? Section(PlexRequest r)
    {
        var parts = r.Path.Split('/');
        if (parts.Length != 4)
            return null;
        var account = AccountOf(r)!;
        var section = SectionsOf(account).FirstOrDefault(x => (string?)x["key"] == parts[2]);
        if (section is null)
            return new PlexResponse(HttpStatusCode.Unauthorized, "");
        return parts[3] switch
        {
            "prefs" => new PlexResponse(HttpStatusCode.OK, PlexFakeServer.Fixture("episode-ordering", "section-prefs.json")),
            "all" when (string?)section["type"] == "movie" => Ok(Items(section, account, parts[2])),
            "allLeaves" when (string?)section["type"] == "show" => Ok(Items(section, account, parts[2])),
            _ => new PlexResponse(HttpStatusCode.BadRequest, ""),
        };
    }

    private JsonObject Items(JsonObject section, string account, string sectionId) => Container(new JsonObject
    {
        ["librarySectionID"] = int.Parse(sectionId, CultureInfo.InvariantCulture),
        ["Metadata"] = new JsonArray([.. section["Metadata"]!.AsArray().Select(m => (JsonNode)WithState(m!.AsObject(), account))]),
    });

    private JsonObject WithState(JsonObject item, string account)
    {
        var copy = item.DeepClone().AsObject();
        if (_library["states"]![account]?[(string)item["ratingKey"]!] is JsonObject state)
        {
            foreach (var (name, value) in state)
                copy[name] = value?.DeepClone();
        }
        return copy;
    }

    private PlexResponse Metadata(PlexRequest r)
    {
        var account = AccountOf(r)!;
        var ids = r.Path["library/metadata/".Length..].Split(',');
        if (r.Query.ContainsKey("includePreferences"))
        {
            // Serie: synthetische IDs, Ordnung „Bibliothek“ ("").
            return Ok(Container(new JsonObject
            {
                ["Metadata"] = new JsonArray(new JsonObject
                {
                    ["ratingKey"] = ids[0],
                    ["type"] = "show",
                    ["guid"] = "plex://synthetic/show/" + ids[0],
                    ["Guid"] = new JsonArray(new JsonObject { ["id"] = "tvdb://" + ids[0] }),
                    ["Preferences"] = new JsonObject { ["Setting"] = new JsonArray(new JsonObject { ["id"] = "showOrdering", ["value"] = "", ["default"] = "" }) },
                }),
            }));
        }
        var found = new JsonArray();
        foreach (var section in SectionsOf(account))
        {
            foreach (var item in section["Metadata"]!.AsArray().Select(m => m!.AsObject()).Where(m => ids.Contains((string?)m["ratingKey"])))
            {
                var withState = WithState(item, account);
                withState["librarySectionID"] = int.Parse((string)section["key"]!, CultureInfo.InvariantCulture);
                found.Add(withState);
            }
        }
        return Ok(Container(new JsonObject { ["Metadata"] = found }));
    }

    private JsonObject History(PlexRequest r)
    {
        var entries = AllHistory().Select(e => e!.AsObject()).Concat(ExtraHistory.Select(e => e.DeepClone().AsObject()));
        if (r.Query.TryGetValue("accountID", out var account))
            entries = entries.Where(e => e["accountID"]!.ToString() == account);
        if (r.Query.TryGetValue("viewedAt>", out var since))
            entries = entries.Where(e => (long)e["viewedAt"]! > long.Parse(since, CultureInfo.InvariantCulture));
        if (r.Query.TryGetValue("metadataItemID", out var item))
            entries = entries.Where(e => (string?)e["ratingKey"] == item);
        return Container(new JsonObject { ["Metadata"] = new JsonArray([.. entries.Select(e => (JsonNode)e.DeepClone())]) });
    }

    private static JsonObject Container(JsonObject container)
    {
        container["size"] = container["Metadata"] is JsonArray a ? a.Count : container["Directory"] is JsonArray d ? d.Count : 0;
        return new JsonObject { ["MediaContainer"] = container };
    }
}
