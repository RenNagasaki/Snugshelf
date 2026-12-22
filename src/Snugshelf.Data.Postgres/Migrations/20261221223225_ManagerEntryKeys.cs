using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class ManagerEntryKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "FailureCode",
                table: "MediaRequest",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(64)",
                oldMaxLength: 64,
                oldNullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Points",
                table: "ExternalService",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            // Decision 3 of contract 1.5.0: renamed on the text so key order and spacing stay and the row never grows;
            // only rows that still carry an old name are touched.
            migrationBuilder.Sql($$"""
                UPDATE "ExternalService" SET "Points" = 'request-backend,media-manager';
                UPDATE "CleanupCandidate" SET "FilesDeleted" = {{Renamed("\"FilesDeleted\"", UpRenames)}}
                WHERE "FilesDeleted" ~ '"(arrFileId|instanceId|arrEntryId)":';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Refuses before any change when a key is no canonical int, a file names another addon's service, a restored
            // row would outgrow its column or a failure code is too long for the old one.
            migrationBuilder.Sql($$"""
                DO $$
                BEGIN
                  IF EXISTS (SELECT 1 FROM "MediaRequest" WHERE length("FailureCode") > 64)
                    OR EXISTS (SELECT 1 FROM "CleanupCandidate" AS c, jsonb_array_elements(c."FilesDeleted"::jsonb) AS e
                        WHERE jsonb_typeof(e) = 'object' AND ({{NotArrKey("fileKey")}} OR {{NotArrKey("entryKey")}}
                          OR (COALESCE(jsonb_typeof(e -> 'serviceId'), 'null') <> 'null'
                            AND (jsonb_typeof(e -> 'serviceId') <> 'string'
                              OR EXISTS (SELECT 1 FROM "ExternalService" AS s WHERE s."Id"::text = lower(e ->> 'serviceId') AND s."AddonId" <> 'snugshelf.arr')))))
                    OR EXISTS (SELECT 1 FROM "CleanupCandidate"
                        WHERE "FilesDeleted" ~ '"(fileKey|serviceId|entryKey)":' AND length({{Renamed("\"FilesDeleted\"", DownRenames)}}) > 100000) THEN
                    RAISE EXCEPTION 'ManagerEntryKeys cannot be reverted: a deleted file carries keys or a service the old *arr columns cannot hold, a restored row would be too long, or a failure code is longer than 64 characters';
                  END IF;
                END $$;
                UPDATE "CleanupCandidate" SET "FilesDeleted" = {{Renamed("\"FilesDeleted\"", DownRenames)}}
                WHERE "FilesDeleted" ~ '"(fileKey|serviceId|entryKey)":';
                """);

            migrationBuilder.DropColumn(
                name: "Points",
                table: "ExternalService");

            migrationBuilder.AlterColumn<string>(
                name: "FailureCode",
                table: "MediaRequest",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200,
                oldNullable: true);
        }

        private static readonly (string Pattern, string Replacement)[] UpRenames =
        [
            ("\"arrFileId\":(\\s*)(-?[0-9]+)", "\"fileKey\":\\1\"\\2\""),
            ("\"arrFileId\":(\\s*)null", "\"fileKey\":\\1null"),
            ("\"arrEntryId\":(\\s*)(-?[0-9]+)", "\"entryKey\":\\1\"\\2\""),
            ("\"arrEntryId\":(\\s*)null", "\"entryKey\":\\1null"),
            ("\"instanceId\":", "\"serviceId\":"),
        ];

        private static readonly (string Pattern, string Replacement)[] DownRenames =
        [
            ("\"fileKey\":(\\s*)\"([0-9]+)\"", "\"arrFileId\":\\1\\2"),
            ("\"fileKey\":(\\s*)null", "\"arrFileId\":\\1null"),
            ("\"entryKey\":(\\s*)\"([0-9]+)\"", "\"arrEntryId\":\\1\\2"),
            ("\"entryKey\":(\\s*)null", "\"arrEntryId\":\\1null"),
            ("\"serviceId\":", "\"instanceId\":"),
        ];

        private static string Renamed(string column, (string Pattern, string Replacement)[] renames) =>
            renames.Aggregate(column, (text, r) => $"regexp_replace({text}, '{r.Pattern}', '{r.Replacement}', 'g')");

        private static string NotArrKey(string key) =>
            $"(COALESCE(jsonb_typeof(e -> '{key}'), 'null') <> 'null' AND CASE WHEN jsonb_typeof(e -> '{key}') = 'string' "
            + $"AND (e ->> '{key}') ~ '^(0|[1-9][0-9]{{0,9}})$' THEN (e ->> '{key}')::bigint > 2147483647 ELSE true END)";
    }
}
