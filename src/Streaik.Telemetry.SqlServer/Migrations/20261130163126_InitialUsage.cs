using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Streaik.Telemetry.SqlServer.Migrations;

/// <inheritdoc />
public partial class _20261130163126_InitialUsage : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "UsageRecords",
            schema: "dbo",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Timestamp = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                UserId = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                Endpoint = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: false),
                Provider = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                Model = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Usage = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Cost = table.Column<decimal>(type: "decimal(28,12)", precision: 28, scale: 12, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UsageRecords", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_UsageRecords_UserId_Timestamp",
            schema: "dbo",
            table: "UsageRecords",
            columns: new[] { "UserId", "Timestamp" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "UsageRecords",
            schema: "dbo");
    }
}
