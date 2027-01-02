namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Erlaubte Projektreferenzen laut ARCHITECTURE §3:
/// Server → {Fachmodule} → Data → Core, Data.Postgres/Data.Sqlite → Data, und nur der Server
/// referenziert die beiden Provider. Fachmodule kennen einander nicht. The addon contract references nothing of the
/// solution; the server references it (D160), and so does <c>Snugshelf.Metadata</c>, which uses
/// metadata and catalogue providers in the shape of the contract (D169). <c>Snugshelf.Integrations</c> (the
/// request workflow and the syncs) and <c>Snugshelf.Cleanup</c> (deletion through a media manager) use
/// the request backend and media manager contract (contract 1.5.0). <c>Snugshelf.Import</c> (the registry
/// adapters of the import sources) uses the import source contract (contract 1.6.0). A first-party addon references
/// the addon contract only, and no project references an addon: the host loads it from the bundle (D175).
/// </summary>
public static class Layering
{
    public const string Core = "Snugshelf.Core";
    public const string Data = "Snugshelf.Data";
    public const string DataPostgres = "Snugshelf.Data.Postgres";
    public const string DataSqlite = "Snugshelf.Data.Sqlite";
    public const string Server = "Snugshelf.Server";
    public const string AddonsAbstractions = "Snugshelf.Addons.Abstractions";
    public const string AddonsArr = "Snugshelf.Addons.Arr";
    public const string AddonsNfo = "Snugshelf.Addons.Nfo";
    public const string AddonsPlex = "Snugshelf.Addons.Plex";
    public const string AddonsTmdb = "Snugshelf.Addons.Tmdb";
    public const string AddonsVideo = "Snugshelf.Addons.Video";
    public const string AddonsYouTube = "Snugshelf.Addons.YouTube";
    public const string Metadata = "Snugshelf.Metadata";
    public const string Cleanup = "Snugshelf.Cleanup";
    public const string Integrations = "Snugshelf.Integrations";
    public const string Import = "Snugshelf.Import";

    public static readonly IReadOnlyList<string> Modules =
    [
        "Snugshelf.Scanning",
        Metadata,
        "Snugshelf.Streaming",
        Cleanup,
        Integrations,
        Import,
    ];

    public static readonly IReadOnlyList<string> FirstPartyAddons = [AddonsArr, AddonsNfo, AddonsPlex, AddonsTmdb, AddonsVideo, AddonsYouTube];

    /// <summary>Alle Projekte unter src/, die die Regeln kennen. Ein neues Projekt muss hier eingeordnet werden.</summary>
    public static IReadOnlyList<string> AllProjects { get; } =
        [Core, Data, DataPostgres, DataSqlite, .. Modules, Server, AddonsAbstractions, .. FirstPartyAddons];

    /// <summary>Projekte, in denen Raw SQL erlaubt ist (DATABASE.md, „Regel“).</summary>
    public static IReadOnlySet<string> RawSqlAllowed { get; } = new HashSet<string>(StringComparer.Ordinal) { DataPostgres, DataSqlite };

    /// <summary>Welche Projekte ein Projekt direkt referenzieren darf.</summary>
    public static IReadOnlySet<string> AllowedReferences(string project)
    {
        var allowed = new HashSet<string>(StringComparer.Ordinal);
        if (project is Core or AddonsAbstractions)
        {
            return allowed;
        }

        if (FirstPartyAddons.Contains(project))
        {
            allowed.Add(AddonsAbstractions);
        }
        else if (project == Data)
        {
            allowed.Add(Core);
        }
        else if (project is DataPostgres or DataSqlite || Modules.Contains(project))
        {
            allowed.UnionWith([Data, Core]);
            if (project is Metadata or Cleanup or Integrations or Import)
                allowed.Add(AddonsAbstractions);
        }
        else if (project == Server)
        {
            allowed.UnionWith([.. Modules, Data, Core, DataPostgres, DataSqlite, AddonsAbstractions]);
        }

        return allowed;
    }

    /// <summary>Liefert je unerlaubter Kante eine lesbare Meldung. Leer heißt: alles in Ordnung.</summary>
    public static IReadOnlyList<string> Violations(IReadOnlyDictionary<string, IReadOnlyCollection<string>> graph)
    {
        var result = new List<string>();
        foreach (var (project, references) in graph.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!AllProjects.Contains(project))
            {
                result.Add($"{project}: unbekanntes Projekt, in Layering einordnen");
                continue;
            }

            var allowed = AllowedReferences(project);
            foreach (var reference in references.Order(StringComparer.Ordinal))
            {
                if (!allowed.Contains(reference))
                {
                    result.Add($"{project} → {reference} ist nicht erlaubt");
                }
            }
        }

        return result;
    }
}
