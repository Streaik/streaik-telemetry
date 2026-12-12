using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Streaik.Telemetry.SqlServer.Migrations;

/// <inheritdoc />
public partial class _20261212162753_NormalizeUsageClients : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "ClientId",
            schema: "dbo",
            table: "UsageRecords",
            type: "int",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "UsageClients",
            schema: "dbo",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ClientName = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                Digest = table.Column<byte[]>(type: "binary(32)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UsageClients", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_UsageClients_Digest",
            schema: "dbo",
            table: "UsageClients",
            column: "Digest",
            unique: true);

        // Use the same digest as the writer, independent of the database collation.
        RunBatch(migrationBuilder, $"""
            SET XACT_ABORT ON;

            INSERT INTO [dbo].[UsageClients] ([Digest], [ClientName])
            SELECT h.[Digest], MIN(r.[ClientName])
            FROM [dbo].[UsageRecords] AS r
            CROSS APPLY (VALUES ({ClientDigest})) AS h([Digest])
            WHERE r.[ClientName] IS NOT NULL
            GROUP BY h.[Digest];

            UPDATE r SET [ClientId] = c.[Id]
            FROM [dbo].[UsageRecords] AS r
            INNER JOIN [dbo].[UsageClients] AS c ON c.[Digest] = {ClientDigest};

            IF EXISTS (
                SELECT 1 FROM [dbo].[UsageRecords] AS r
                LEFT JOIN [dbo].[UsageClients] AS c ON c.[Id] = r.[ClientId]
                WHERE r.[ClientName] IS NOT NULL AND (
                    c.[Id] IS NULL
                    OR DATALENGTH(r.[ClientName]) <> DATALENGTH(c.[ClientName])
                    OR CONVERT(varbinary(max), r.[ClientName]) <> CONVERT(varbinary(max), c.[ClientName])
                )
            )
                THROW 51003, 'Usage client normalization did not preserve the exact client names.', 1;
            """);

        migrationBuilder.AddForeignKey(
            name: "FK_UsageRecords_UsageClients_ClientId",
            schema: "dbo",
            table: "UsageRecords",
            column: "ClientId",
            principalSchema: "dbo",
            principalTable: "UsageClients",
            principalColumn: "Id");

        UpdateView(migrationBuilder, "c.[ClientName]",
            "\nLEFT JOIN [dbo].[UsageClients] AS c ON c.[Id] = r.[ClientId]");
        migrationBuilder.DropColumn(
            name: "ClientName",
            schema: "dbo",
            table: "UsageRecords");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ClientName",
            schema: "dbo",
            table: "UsageRecords",
            type: "nvarchar(2048)",
            maxLength: 2048,
            nullable: true);

        RunBatch(migrationBuilder, """
            SET XACT_ABORT ON;

            UPDATE r SET [ClientName] = c.[ClientName]
            FROM [dbo].[UsageRecords] AS r
            INNER JOIN [dbo].[UsageClients] AS c ON c.[Id] = r.[ClientId];
            """);
        UpdateView(migrationBuilder, "r.[ClientName]", "");

        migrationBuilder.DropForeignKey(
            name: "FK_UsageRecords_UsageClients_ClientId",
            schema: "dbo",
            table: "UsageRecords");

        migrationBuilder.DropTable(
            name: "UsageClients",
            schema: "dbo");

        migrationBuilder.DropColumn(
            name: "ClientId",
            schema: "dbo",
            table: "UsageRecords");
    }

    private const string ClientDigest = "CONVERT(binary(32), HASHBYTES('SHA2_256', r.[ClientName]))";

    private static void UpdateView(MigrationBuilder migrationBuilder, string clientColumn, string clientJoin)
        => RunBatch(migrationBuilder, $"""
            ALTER VIEW [dbo].[UsageRecordsExpanded] AS
            SELECT r.[Id], r.[Timestamp], s.[Subject] AS [UserId], e.[Endpoint], t.[Provider], t.[Model],
                   r.[Usage], r.[Cost], r.[InputTokens], r.[OutputTokens], {clientColumn}
            FROM [dbo].[UsageRecords] AS r
            INNER JOIN [dbo].[UsageSubjects] AS s ON s.[Id] = r.[SubjectId]
            INNER JOIN [dbo].[UsageEndpoints] AS e ON e.[Id] = r.[EndpointId]
            INNER JOIN [dbo].[UsageTargets] AS t ON t.[Id] = r.[TargetId]{clientJoin};
            """);

    // Compile only after the new columns exist, including in an idempotent migration script.
    private static void RunBatch(MigrationBuilder migrationBuilder, string sql)
        => migrationBuilder.Sql("EXEC(N'" + sql.Replace("'", "''") + "');");
}
