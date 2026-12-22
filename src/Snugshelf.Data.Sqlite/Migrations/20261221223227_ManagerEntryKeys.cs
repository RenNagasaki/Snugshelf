using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class ManagerEntryKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Points",
                table: "ExternalService",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            // Decision 3 of contract 1.5.0: rebuilt minified, element order kept (the key order inside an element may
            // change); only rows that still carry an old name are touched.
            migrationBuilder.Sql($$"""
                UPDATE "ExternalService" SET "Points" = 'request-backend,media-manager';
                UPDATE "CleanupCandidate" SET "FilesDeleted" = {{Renamed("\"CleanupCandidate\".\"FilesDeleted\"", UpRenames)}}
                WHERE {{Carries("\"CleanupCandidate\".\"FilesDeleted\"", "'arrFileId', 'instanceId', 'arrEntryId'")}};
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Refuses before any change when a key is no canonical int, a file names another addon's service, a restored
            // row would outgrow its column or a failure code is too long for the old one.
            migrationBuilder.Sql($$"""
                CREATE TEMP TABLE "ManagerEntryKeysDownGuard" ("Rows" INTEGER NOT NULL, CONSTRAINT "ManagerEntryKeysDownGuard" CHECK ("Rows" = 0));
                INSERT INTO "ManagerEntryKeysDownGuard" ("Rows")
                SELECT (SELECT COUNT(*) FROM "MediaRequest" WHERE length("FailureCode") > 64)
                    + (SELECT COUNT(*) FROM "CleanupCandidate" AS c, json_each(c."FilesDeleted") AS e
                        WHERE {{NotArrKey("fileKey")}} OR {{NotArrKey("entryKey")}}
                          OR (COALESCE(json_type({{Element}}, '$.serviceId'), 'null') <> 'null'
                            AND (json_type({{Element}}, '$.serviceId') <> 'text'
                              OR EXISTS (SELECT 1 FROM "ExternalService" AS s
                                WHERE lower(s."Id") = lower(json_extract({{Element}}, '$.serviceId')) AND s."AddonId" <> 'snugshelf.arr'))))
                    + (SELECT COUNT(*) FROM "CleanupCandidate" AS c
                        WHERE {{Carries("c.\"FilesDeleted\"", "'fileKey', 'serviceId', 'entryKey'")}}
                          AND length({{Renamed("c.\"FilesDeleted\"", DownRenames)}}) > 100000);
                DROP TABLE "ManagerEntryKeysDownGuard";
                UPDATE "CleanupCandidate" SET "FilesDeleted" = {{Renamed("\"CleanupCandidate\".\"FilesDeleted\"", DownRenames)}}
                WHERE {{Carries("\"CleanupCandidate\".\"FilesDeleted\"", "'fileKey', 'serviceId', 'entryKey'")}};
                """);

            migrationBuilder.DropColumn(
                name: "Points",
                table: "ExternalService");
        }

        private const string Element = "CASE WHEN e.\"type\" = 'object' THEN e.\"value\" ELSE '{}' END";

        private static readonly (string From, string To, string Convert)[] UpRenames =
        [
            ("arrFileId", "fileKey", "CAST(p.\"atom\" AS TEXT)"),
            ("instanceId", "serviceId", "p.\"value\""),
            ("arrEntryId", "entryKey", "CAST(p.\"atom\" AS TEXT)"),
        ];

        private static readonly (string From, string To, string Convert)[] DownRenames =
        [
            ("fileKey", "arrFileId", "CAST(p.\"atom\" AS INTEGER)"),
            ("serviceId", "instanceId", "p.\"value\""),
            ("entryKey", "arrEntryId", "CAST(p.\"atom\" AS INTEGER)"),
        ];

        /// <summary>The array rebuilt with every element's keys renamed; a renamed number or text is converted, null stays null.</summary>
        private static string Renamed(string column, (string From, string To, string Convert)[] renames)
        {
            var keys = string.Concat(renames.Select(r => $" WHEN '{r.From}' THEN '{r.To}'"));
            var values = string.Concat(renames.Select(r => $" WHEN p.\"key\" = '{r.From}' AND p.\"type\" IN ('integer', 'text') THEN {r.Convert}"));
            return $"""
                (SELECT json_group_array(CASE WHEN e."type" = 'object' THEN json((
                    SELECT json_group_object(CASE p."key"{keys} ELSE p."key" END,
                        CASE{values}
                            WHEN p."type" = 'true' THEN json('true') WHEN p."type" = 'false' THEN json('false')
                            WHEN p."type" IN ('object', 'array') THEN json(p."value") ELSE p."value" END)
                    FROM json_each(e."value") AS p))
                    WHEN e."type" = 'array' THEN json(e."value") WHEN e."type" = 'true' THEN json('true') WHEN e."type" = 'false' THEN json('false')
                    ELSE e."value" END ORDER BY e."key")
                FROM json_each({column}) AS e)
                """;
        }

        private static string Carries(string column, string names) =>
            $"EXISTS (SELECT 1 FROM json_each({column}) AS e, json_each({Element}) AS p WHERE p.\"key\" IN ({names}))";

        private static string NotArrKey(string key) =>
            $"(COALESCE(json_type({Element}, '$.{key}'), 'null') <> 'null' AND NOT (json_type({Element}, '$.{key}') = 'text' "
            + $"AND {Canonical($"json_extract({Element}, '$.{key}')")}))";

        private static string Canonical(string value) =>
            $"({value} <> '' AND {value} NOT GLOB '*[^0-9]*' AND length({value}) <= 10 AND ({value} = '0' OR substr({value}, 1, 1) <> '0') "
            + $"AND CAST({value} AS INTEGER) <= 2147483647)";
    }
}
