using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Synap.Infrastructure.Persistence.Migrations
{
    /// <summary>objetivos-en-ambitos design.md D1: tablas de objetivos y de sus enlaces con tareas, vacías al principio.</summary>
    public partial class AddGoals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "goals",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    area_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    target_date = table.Column<DateOnly>(type: "date", nullable: true),
                    measure = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    start_value = table.Column<decimal>(type: "numeric(11,2)", precision: 11, scale: 2, nullable: true),
                    current_value = table.Column<decimal>(type: "numeric(11,2)", precision: 11, scale: 2, nullable: true),
                    target_value = table.Column<decimal>(type: "numeric(11,2)", precision: 11, scale: 2, nullable: true),
                    unit = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    achieved_at = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp without time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_goals", x => x.id);
                    table.ForeignKey(
                        name: "FK_goals_areas_area_id",
                        column: x => x.area_id,
                        principalTable: "areas",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "goal_tasks",
                columns: table => new
                {
                    task_id = table.Column<Guid>(type: "uuid", nullable: false),
                    goal_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_goal_tasks", x => new { x.goal_id, x.task_id });
                    table.ForeignKey(
                        name: "FK_goal_tasks_goals_goal_id",
                        column: x => x.goal_id,
                        principalTable: "goals",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_goal_tasks_tasks_task_id",
                        column: x => x.task_id,
                        principalTable: "tasks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "idx_goal_tasks_task_id",
                table: "goal_tasks",
                column: "task_id");

            migrationBuilder.CreateIndex(
                name: "idx_goals_area_id",
                table: "goals",
                column: "area_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "goal_tasks");

            migrationBuilder.DropTable(
                name: "goals");
        }
    }
}
