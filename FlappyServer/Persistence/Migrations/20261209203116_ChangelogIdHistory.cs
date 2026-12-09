using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlappyServer.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChangelogIdHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "LastChangelogId",
                table: "flappy_store_state",
                type: "bigint",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastChangelogId",
                table: "flappy_store_state");
        }
    }
}
