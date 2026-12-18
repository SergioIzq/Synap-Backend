using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Synap.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// bandeja-y-revision-semanal: marca de bandeja en notas y tareas y aviso de la revisión semanal
    /// en usuarios. Aditiva: lo existente queda fuera de la bandeja y el aviso, desactivado.
    /// </summary>
    public partial class AddInboxAndWeeklyReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "weekly_review_last_completed_at",
                table: "users",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "weekly_review_reminder_day",
                table: "users",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "weekly_review_reminder_enabled",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "weekly_review_reminder_hour",
                table: "users",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "weekly_review_reminder_last_resolved_week",
                table: "users",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "inbox_origin",
                table: "tasks",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "inbox_origin",
                table: "notes",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_users_weekly_review_reminder_enabled",
                table: "users",
                column: "weekly_review_reminder_enabled",
                filter: "weekly_review_reminder_enabled");

            migrationBuilder.CreateIndex(
                name: "idx_tasks_area_inbox",
                table: "tasks",
                column: "area_id",
                filter: "inbox_origin IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "idx_notes_user_inbox",
                table: "notes",
                column: "user_id",
                filter: "inbox_origin IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_users_weekly_review_reminder_enabled",
                table: "users");

            migrationBuilder.DropIndex(
                name: "idx_tasks_area_inbox",
                table: "tasks");

            migrationBuilder.DropIndex(
                name: "idx_notes_user_inbox",
                table: "notes");

            migrationBuilder.DropColumn(
                name: "weekly_review_last_completed_at",
                table: "users");

            migrationBuilder.DropColumn(
                name: "weekly_review_reminder_day",
                table: "users");

            migrationBuilder.DropColumn(
                name: "weekly_review_reminder_enabled",
                table: "users");

            migrationBuilder.DropColumn(
                name: "weekly_review_reminder_hour",
                table: "users");

            migrationBuilder.DropColumn(
                name: "weekly_review_reminder_last_resolved_week",
                table: "users");

            migrationBuilder.DropColumn(
                name: "inbox_origin",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "inbox_origin",
                table: "notes");
        }
    }
}
