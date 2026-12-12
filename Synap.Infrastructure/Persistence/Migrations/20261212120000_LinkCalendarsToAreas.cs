using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Synap.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Sustituye la clasificación Personal/Trabajo de los calendarios por un ámbito raíz
    /// (vista-hoy design.md D5 y D6). Cada calendario se liga al ámbito raíz no archivado del usuario
    /// llamado como su clasificación («Personal» o «Trabajo», sin mayúsculas ni acentos); los demás
    /// quedan sin ámbito.
    /// </summary>
    public partial class LinkCalendarsToAreas : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "area_id",
                table: "calendars",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE calendars c
                SET area_id = a.id
                FROM areas a
                WHERE a.user_id = c.user_id
                  AND a.parent_id IS NULL
                  AND a.archived_at IS NULL
                  AND a.name_key = CASE c.scope WHEN 'personal' THEN 'personal' WHEN 'work' THEN 'trabajo' END;
                """);

            migrationBuilder.DropColumn(
                name: "scope",
                table: "calendars");

            migrationBuilder.CreateIndex(
                name: "idx_calendars_area_id",
                table: "calendars",
                column: "area_id",
                filter: "area_id IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_calendars_areas_area_id",
                table: "calendars",
                column: "area_id",
                principalTable: "areas",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_calendars_areas_area_id",
                table: "calendars");

            migrationBuilder.DropIndex(
                name: "idx_calendars_area_id",
                table: "calendars");

            migrationBuilder.AddColumn<string>(
                name: "scope",
                table: "calendars",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "personal");

            migrationBuilder.Sql("""
                UPDATE calendars c
                SET scope = 'work'
                FROM areas a
                WHERE a.id = c.area_id AND a.name_key = 'trabajo';
                """);

            migrationBuilder.DropColumn(
                name: "area_id",
                table: "calendars");
        }
    }
}
