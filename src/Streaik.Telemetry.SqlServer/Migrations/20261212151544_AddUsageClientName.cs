using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Streaik.Telemetry.SqlServer.Migrations;

/// <inheritdoc />
public partial class _20261212151544_AddUsageClientName : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ClientName",
            schema: "dbo",
            table: "UsageRecords",
            type: "nvarchar(2048)",
            maxLength: 2048,
            nullable: true);
        UpdateView(migrationBuilder, ", r.[ClientName]");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        UpdateView(migrationBuilder, "");
        migrationBuilder.DropColumn(
            name: "ClientName",
            schema: "dbo",
            table: "UsageRecords");
    }

    // EXEC keeps ALTER VIEW valid inside the conditional batch of an idempotent migration script.
    private static void UpdateView(MigrationBuilder migrationBuilder, string clientColumn) => migrationBuilder.Sql($"""
        EXEC(N'ALTER VIEW [dbo].[UsageRecordsExpanded] AS
        SELECT r.[Id], r.[Timestamp], s.[Subject] AS [UserId], e.[Endpoint], t.[Provider], t.[Model],
               r.[Usage], r.[Cost], r.[InputTokens], r.[OutputTokens]{clientColumn}
        FROM [dbo].[UsageRecords] AS r
        INNER JOIN [dbo].[UsageSubjects] AS s ON s.[Id] = r.[SubjectId]
        INNER JOIN [dbo].[UsageEndpoints] AS e ON e.[Id] = r.[EndpointId]
        INNER JOIN [dbo].[UsageTargets] AS t ON t.[Id] = r.[TargetId];');
        """);
}
