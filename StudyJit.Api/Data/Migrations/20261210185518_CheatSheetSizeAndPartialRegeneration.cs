using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StudyJit.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class CheatSheetSizeAndPartialRegeneration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "CheatSheetHandwritten",
                table: "Quizzes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "CheatSheetSize",
                table: "Quizzes",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "full");

            migrationBuilder.AddColumn<List<string>>(
                name: "QueuedParts",
                table: "Quizzes",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CheatSheetHandwritten",
                table: "Quizzes");

            migrationBuilder.DropColumn(
                name: "CheatSheetSize",
                table: "Quizzes");

            migrationBuilder.DropColumn(
                name: "QueuedParts",
                table: "Quizzes");
        }
    }
}
