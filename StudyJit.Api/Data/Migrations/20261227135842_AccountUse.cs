using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StudyJit.Api.Data.Migrations;

/// <inheritdoc />
public partial class _20261227135842_AccountUse : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "account_use",
            columns: table => new
            {
                UserId = table.Column<string>(type: "text", nullable: false),
                LastUsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                DeactivatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                DeactivatedDays = table.Column<int>(type: "integer", nullable: true),
                KeepActive = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_account_use", x => x.UserId);
                table.ForeignKey(
                    name: "FK_account_use_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "account_use");
    }
}
