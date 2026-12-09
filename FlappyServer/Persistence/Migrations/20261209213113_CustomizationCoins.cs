using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlappyServer.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CustomizationCoins : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "CoinPipes",
                table: "flappy_accounts",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "Coins",
                table: "flappy_accounts",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "EquippedCosmetics",
                table: "flappy_accounts",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string[]>(
                name: "OwnedCosmetics",
                table: "flappy_accounts",
                type: "text[]",
                nullable: false,
                defaultValueSql: "ARRAY[]::text[]");

            migrationBuilder.AddColumn<string>(
                name: "Theme",
                table: "flappy_accounts",
                type: "text",
                nullable: false,
                defaultValue: "classic");

            migrationBuilder.CreateTable(
                name: "flappy_coin_awards",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_flappy_coin_awards", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "flappy_coin_awards");

            migrationBuilder.DropColumn(
                name: "CoinPipes",
                table: "flappy_accounts");

            migrationBuilder.DropColumn(
                name: "Coins",
                table: "flappy_accounts");

            migrationBuilder.DropColumn(
                name: "EquippedCosmetics",
                table: "flappy_accounts");

            migrationBuilder.DropColumn(
                name: "OwnedCosmetics",
                table: "flappy_accounts");

            migrationBuilder.DropColumn(
                name: "Theme",
                table: "flappy_accounts");
        }
    }
}
