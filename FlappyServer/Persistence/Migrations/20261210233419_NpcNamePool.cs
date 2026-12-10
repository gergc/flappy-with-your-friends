using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlappyServer.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NpcNamePool : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Names",
                table: "flappy_npc_settings",
                type: "text",
                nullable: false,
                defaultValue: "Pip\nWren\nSkipper\nJuniper\nPebble\nMango\nClover\nSunny\nNimbus\nPogo\nKiki\nScout");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Names",
                table: "flappy_npc_settings");
        }
    }
}
