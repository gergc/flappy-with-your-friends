using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlappyServer.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class QuickPlayNpcSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "flappy_npc_settings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    OneHuman = table.Column<int>(type: "integer", nullable: false),
                    TwoHumans = table.Column<int>(type: "integer", nullable: false),
                    ThreeHumans = table.Column<int>(type: "integer", nullable: false),
                    MinScore = table.Column<int>(type: "integer", nullable: false),
                    MaxScore = table.Column<int>(type: "integer", nullable: false),
                    FastReaction = table.Column<int>(type: "integer", nullable: false),
                    SlowReaction = table.Column<int>(type: "integer", nullable: false),
                    AimFlapPercent = table.Column<int>(type: "integer", nullable: false),
                    AimGapPercent = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_flappy_npc_settings", x => x.Id);
                    table.CheckConstraint("single_npc_settings", "\"Id\" = 1");
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "flappy_npc_settings");
        }
    }
}
