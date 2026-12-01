using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Streaik.Telemetry.SqlServer.Migrations;

/// <inheritdoc />
public partial class _20261201164658_AddUsageTokenCounts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "InputTokens",
            schema: "dbo",
            table: "UsageRecords",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "OutputTokens",
            schema: "dbo",
            table: "UsageRecords",
            type: "bigint",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "InputTokens",
            schema: "dbo",
            table: "UsageRecords");

        migrationBuilder.DropColumn(
            name: "OutputTokens",
            schema: "dbo",
            table: "UsageRecords");
    }
}
