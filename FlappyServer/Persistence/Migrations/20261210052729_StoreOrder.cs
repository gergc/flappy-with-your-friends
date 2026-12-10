using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlappyServer.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StoreOrder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "flappy_store_order",
                columns: table => new
                {
                    Category = table.Column<string>(type: "text", nullable: false),
                    ItemIds = table.Column<string[]>(type: "text[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_flappy_store_order", x => x.Category);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "flappy_store_order");
        }
    }
}
