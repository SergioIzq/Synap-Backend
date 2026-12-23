using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Synap.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddKashConnections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "kash_connections",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_encrypted = table.Column<string>(type: "text", nullable: false),
                    token_last4 = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    connected_at = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    needs_reconnect_since = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    in_briefing = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp without time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_kash_connections", x => x.user_id);
                    table.ForeignKey(
                        name: "FK_kash_connections_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "kash_connections");
        }
    }
}
