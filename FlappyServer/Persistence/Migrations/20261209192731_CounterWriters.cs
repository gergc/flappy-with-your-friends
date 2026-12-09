using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlappyServer.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CounterWriters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "flappy_counter_writers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_flappy_counter_writers", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "flappy_counter_writers");
        }
    }
}
