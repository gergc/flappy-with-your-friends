using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace FlappyServer.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GuestExpiryCrewIdentityAndAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LastActiveUtc",
                table: "flappy_guest_devices",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "CURRENT_TIMESTAMP");

            migrationBuilder.AddColumn<string>(
                name: "CrewIdentity",
                table: "flappy_accounts",
                type: "text",
                nullable: true);

            migrationBuilder.Sql("CREATE INDEX flappy_settings_player_lower ON flappy_settings (lower(player));");

            migrationBuilder.CreateTable(
                name: "flappy_admin_audit",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WhenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Actor = table.Column<string>(type: "text", nullable: false),
                    Action = table.Column<string>(type: "text", nullable: false),
                    Target = table.Column<string>(type: "text", nullable: false),
                    Fields = table.Column<string>(type: "text", nullable: false),
                    Result = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_flappy_admin_audit", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_flappy_guest_devices_LastActiveUtc",
                table: "flappy_guest_devices",
                column: "LastActiveUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX flappy_settings_player_lower;");

            migrationBuilder.DropTable(
                name: "flappy_admin_audit");

            migrationBuilder.DropIndex(
                name: "IX_flappy_guest_devices_LastActiveUtc",
                table: "flappy_guest_devices");

            migrationBuilder.DropColumn(
                name: "LastActiveUtc",
                table: "flappy_guest_devices");

            migrationBuilder.DropColumn(
                name: "CrewIdentity",
                table: "flappy_accounts");
        }
    }
}
