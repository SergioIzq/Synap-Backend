using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Synap.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAreaPosition : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "position",
                table: "areas",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Lo que ya existe se numera por nombre dentro de cada padre: el orden visible no cambia
            // al desplegar (ambitos-y-tareas design.md, Migration Plan).
            migrationBuilder.Sql("""
                UPDATE areas a
                SET position = o.position
                FROM (
                    SELECT id, (ROW_NUMBER() OVER (PARTITION BY user_id, parent_id ORDER BY name_key, id) - 1)::int AS position
                    FROM areas
                ) o
                WHERE a.id = o.id;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "position",
                table: "areas");
        }
    }
}
