using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Streaik.Telemetry.SqlServer.Migrations;

public partial class _20261203072349_NormalizeUsageDimensions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "UsageSubjects", schema: "dbo",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                Subject = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                Digest = table.Column<byte[]>(type: "binary(32)", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_UsageSubjects", x => x.Id));

        migrationBuilder.CreateTable(
            name: "UsageEndpoints", schema: "dbo",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                Endpoint = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: false),
                Digest = table.Column<byte[]>(type: "binary(32)", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_UsageEndpoints", x => x.Id));

        migrationBuilder.CreateTable(
            name: "UsageTargets", schema: "dbo",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                Provider = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                Model = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Digest = table.Column<byte[]>(type: "binary(32)", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_UsageTargets", x => x.Id));

        foreach (var (column, table) in Dimensions)
        {
            migrationBuilder.CreateIndex($"IX_{table}_Digest", table, "Digest", schema: "dbo", unique: true);
            migrationBuilder.AddColumn<int>(column, "UsageRecords", type: "int", schema: "dbo", nullable: true);
        }

        // Group by digest, not by collation-sensitive text. The exact check below aborts on any collision.
        RunBatch(migrationBuilder, $"""
            SET XACT_ABORT ON;
            DECLARE @events bigint = (SELECT COUNT_BIG(*) FROM [dbo].[UsageRecords]);

            INSERT INTO [dbo].[UsageSubjects] ([Digest], [Subject])
            SELECT h.[Digest], MIN(r.[UserId]) FROM [dbo].[UsageRecords] AS r
            CROSS APPLY (VALUES ({SubjectDigest})) AS h([Digest])
            GROUP BY h.[Digest];

            INSERT INTO [dbo].[UsageEndpoints] ([Digest], [Endpoint])
            SELECT h.[Digest], MIN(r.[Endpoint]) FROM [dbo].[UsageRecords] AS r
            CROSS APPLY (VALUES ({EndpointDigest})) AS h([Digest])
            GROUP BY h.[Digest];

            INSERT INTO [dbo].[UsageTargets] ([Digest], [Provider], [Model])
            SELECT h.[Digest], MIN(r.[Provider]), MIN(r.[Model]) FROM [dbo].[UsageRecords] AS r
            CROSS APPLY (VALUES ({TargetDigest})) AS h([Digest])
            GROUP BY h.[Digest];

            UPDATE r SET [SubjectId] = s.[Id], [EndpointId] = e.[Id], [TargetId] = t.[Id]
            FROM [dbo].[UsageRecords] AS r
            INNER JOIN [dbo].[UsageSubjects] AS s ON s.[Digest] = {SubjectDigest}
            INNER JOIN [dbo].[UsageEndpoints] AS e ON e.[Digest] = {EndpointDigest}
            INNER JOIN [dbo].[UsageTargets] AS t ON t.[Digest] = {TargetDigest};

            IF ROWCOUNT_BIG() <> @events
                THROW 51000, 'Usage normalization did not backfill every event.', 1;

            IF EXISTS (
                SELECT 1 FROM [dbo].[UsageRecords] AS r
                LEFT JOIN [dbo].[UsageSubjects] AS s ON s.[Id] = r.[SubjectId]
                LEFT JOIN [dbo].[UsageEndpoints] AS e ON e.[Id] = r.[EndpointId]
                LEFT JOIN [dbo].[UsageTargets] AS t ON t.[Id] = r.[TargetId]
                WHERE s.[Id] IS NULL OR e.[Id] IS NULL OR t.[Id] IS NULL
                    OR {TextDiffers("r.[UserId]", "s.[Subject]")}
                    OR {TextDiffers("r.[Endpoint]", "e.[Endpoint]")}
                    OR {TextDiffers("r.[Provider]", "t.[Provider]")}
                    OR {TextDiffers("r.[Model]", "t.[Model]")}
            )
                THROW 51001, 'Usage normalization did not preserve the exact labels.', 1;
            """);

        foreach (var (column, table) in Dimensions)
        {
            migrationBuilder.AlterColumn<int>(column, "UsageRecords", type: "int", schema: "dbo", nullable: false,
                oldClrType: typeof(int), oldType: "int", oldNullable: true);
            migrationBuilder.AddForeignKey($"FK_UsageRecords_{table}_{column}", "UsageRecords", column, table,
                principalColumn: "Id", schema: "dbo", principalSchema: "dbo");
        }

        migrationBuilder.CreateIndex("IX_UsageRecords_SubjectId_Timestamp", "UsageRecords", new[] { "SubjectId", "Timestamp" }, schema: "dbo");
        migrationBuilder.DropIndex("IX_UsageRecords_UserId_Timestamp", "UsageRecords", schema: "dbo");
        foreach (var (column, _) in LegacyColumns)
            migrationBuilder.DropColumn(column, "UsageRecords", schema: "dbo");

        RunBatch(migrationBuilder, """
            CREATE VIEW [dbo].[UsageRecordsExpanded] AS
            SELECT r.[Id], r.[Timestamp], s.[Subject] AS [UserId], e.[Endpoint], t.[Provider], t.[Model],
                   r.[Usage], r.[Cost], r.[InputTokens], r.[OutputTokens]
            FROM [dbo].[UsageRecords] AS r
            INNER JOIN [dbo].[UsageSubjects] AS s ON s.[Id] = r.[SubjectId]
            INNER JOIN [dbo].[UsageEndpoints] AS e ON e.[Id] = r.[EndpointId]
            INNER JOIN [dbo].[UsageTargets] AS t ON t.[Id] = r.[TargetId];
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var (column, length) in LegacyColumns)
            migrationBuilder.AddColumn<string>(column, "UsageRecords", type: UnicodeType(length), schema: "dbo",
                maxLength: length, nullable: true);

        RunBatch(migrationBuilder, """
            SET XACT_ABORT ON;
            DECLARE @events bigint = (SELECT COUNT_BIG(*) FROM [dbo].[UsageRecords]);

            UPDATE r SET [UserId] = s.[Subject], [Endpoint] = e.[Endpoint], [Provider] = t.[Provider], [Model] = t.[Model]
            FROM [dbo].[UsageRecords] AS r
            INNER JOIN [dbo].[UsageSubjects] AS s ON s.[Id] = r.[SubjectId]
            INNER JOIN [dbo].[UsageEndpoints] AS e ON e.[Id] = r.[EndpointId]
            INNER JOIN [dbo].[UsageTargets] AS t ON t.[Id] = r.[TargetId];

            IF ROWCOUNT_BIG() <> @events
                THROW 51002, 'Usage rollback did not restore labels for every event.', 1;
            """);

        foreach (var (column, length) in LegacyColumns)
            migrationBuilder.AlterColumn<string>(column, "UsageRecords", type: UnicodeType(length), schema: "dbo",
                maxLength: length, nullable: false,
                oldClrType: typeof(string), oldType: UnicodeType(length), oldMaxLength: length, oldNullable: true);

        migrationBuilder.CreateIndex("IX_UsageRecords_UserId_Timestamp", "UsageRecords", new[] { "UserId", "Timestamp" }, schema: "dbo");
        migrationBuilder.Sql("DROP VIEW [dbo].[UsageRecordsExpanded];");
        migrationBuilder.DropIndex("IX_UsageRecords_SubjectId_Timestamp", "UsageRecords", schema: "dbo");

        foreach (var (column, table) in Dimensions)
        {
            migrationBuilder.DropForeignKey($"FK_UsageRecords_{table}_{column}", "UsageRecords", schema: "dbo");
            migrationBuilder.DropColumn(column, "UsageRecords", schema: "dbo");
            migrationBuilder.DropTable(table, schema: "dbo");
        }
    }

    private static readonly (string Column, string Table)[] Dimensions =
        [("SubjectId", "UsageSubjects"), ("EndpointId", "UsageEndpoints"), ("TargetId", "UsageTargets")];

    private static readonly (string Column, int? Length)[] LegacyColumns =
        [("UserId", 400), ("Endpoint", 512), ("Provider", 128), ("Model", null)];

    // Match the writer's SQL Server SHA-256 over the original nvarchar bytes. The pair uses two fixed-width hashes.
    private const string SubjectDigest = "CONVERT(binary(32), HASHBYTES('SHA2_256', r.[UserId]))";
    private const string EndpointDigest = "CONVERT(binary(32), HASHBYTES('SHA2_256', r.[Endpoint]))";
    private const string TargetDigest = "CONVERT(binary(32), HASHBYTES('SHA2_256', HASHBYTES('SHA2_256', r.[Provider]) + HASHBYTES('SHA2_256', r.[Model])))";

    private static string TextDiffers(string oldValue, string newValue)
        => $"DATALENGTH({oldValue}) <> DATALENGTH({newValue}) OR CONVERT(varbinary(max), {oldValue}) <> CONVERT(varbinary(max), {newValue})";

    private static string UnicodeType(int? length) => $"nvarchar({length?.ToString() ?? "max"})";

    // Compile only after the new columns exist, including in an idempotent migration script.
    private static void RunBatch(MigrationBuilder migrationBuilder, string sql)
        => migrationBuilder.Sql("EXEC(N'" + sql.Replace("'", "''") + "');");
}
