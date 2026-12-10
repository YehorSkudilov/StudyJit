using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StudyJit.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class CheatSheetOrder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CheatSheetOrder",
                table: "Quizzes",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "forward");

            migrationBuilder.AddColumn<List<string>>(
                name: "CheatSheetSections",
                table: "Quizzes",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CheatSheetOrder",
                table: "Quizzes");

            migrationBuilder.DropColumn(
                name: "CheatSheetSections",
                table: "Quizzes");
        }
    }
}
