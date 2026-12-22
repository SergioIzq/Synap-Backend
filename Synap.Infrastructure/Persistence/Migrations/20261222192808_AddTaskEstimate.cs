using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Synap.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// planificar-mi-dia: la duración estimada de una tarea, en minutos. Aditiva y nullable: las
    /// tareas existentes quedan sin estimar.
    /// </summary>
    public partial class AddTaskEstimate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<short>(
                name: "estimated_minutes",
                table: "tasks",
                type: "smallint",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "estimated_minutes",
                table: "tasks");
        }
    }
}
