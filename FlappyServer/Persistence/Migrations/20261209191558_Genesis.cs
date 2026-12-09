using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlappyServer.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Genesis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "flappy_accounts",
                columns: table => new
                {
                    Name = table.Column<string>(type: "text", nullable: false),
                    PasswordHash = table.Column<string>(type: "text", nullable: false),
                    Xp = table.Column<long>(type: "bigint", nullable: false),
                    Skin = table.Column<string>(type: "text", nullable: false),
                    Accessories = table.Column<int>(type: "integer", nullable: false),
                    Admin = table.Column<bool>(type: "boolean", nullable: false),
                    Banned = table.Column<bool>(type: "boolean", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("flappy_accounts_pkey", x => x.Name);
                });

            migrationBuilder.CreateTable(
                name: "flappy_changelog",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Body = table.Column<string>(type: "text", nullable: false),
                    PublishedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("flappy_changelog_pkey", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "flappy_chat",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Text = table.Column<string>(type: "text", nullable: false),
                    WhenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Level = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("flappy_chat_pkey", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "flappy_crews",
                columns: table => new
                {
                    crew = table.Column<string>(type: "text", nullable: false),
                    Score = table.Column<int>(type: "integer", nullable: false),
                    Members = table.Column<List<string>>(type: "text[]", nullable: true),
                    WhenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("flappy_crews_pkey", x => x.crew);
                });

            migrationBuilder.CreateTable(
                name: "flappy_gameplay",
                columns: table => new
                {
                    mode = table.Column<string>(type: "text", nullable: false),
                    startSpeed = table.Column<double>(type: "double precision", nullable: false),
                    maxSpeed = table.Column<double>(type: "double precision", nullable: false),
                    speedGain = table.Column<double>(type: "double precision", nullable: false),
                    pipesPerLevel = table.Column<int>(type: "integer", nullable: false),
                    startGap = table.Column<double>(type: "double precision", nullable: false),
                    minGap = table.Column<double>(type: "double precision", nullable: false),
                    gapReduction = table.Column<double>(type: "double precision", nullable: false),
                    pipeMargin = table.Column<double>(type: "double precision", nullable: false),
                    maxGapShift = table.Column<double>(type: "double precision", nullable: false),
                    minGapShift = table.Column<double>(type: "double precision", nullable: false),
                    pipeWidth = table.Column<double>(type: "double precision", nullable: false),
                    startSpacing = table.Column<double>(type: "double precision", nullable: false),
                    minSpacing = table.Column<double>(type: "double precision", nullable: false),
                    spacingReduction = table.Column<double>(type: "double precision", nullable: false),
                    firstPipeLead = table.Column<double>(type: "double precision", nullable: false),
                    gravity = table.Column<double>(type: "double precision", nullable: false),
                    flapStrength = table.Column<double>(type: "double precision", nullable: false),
                    maxFallSpeed = table.Column<double>(type: "double precision", nullable: false),
                    birdX = table.Column<double>(type: "double precision", nullable: false),
                    startY = table.Column<double>(type: "double precision", nullable: false),
                    startYSpread = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("flappy_gameplay_pkey", x => x.mode);
                });

            migrationBuilder.CreateTable(
                name: "flappy_player_stats",
                columns: table => new
                {
                    player = table.Column<string>(type: "text", nullable: false),
                    flaps = table.Column<long>(type: "bigint", nullable: false),
                    rounds = table.Column<int>(type: "integer", nullable: false),
                    wins = table.Column<int>(type: "integer", nullable: false),
                    pipes = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("flappy_player_stats_pkey", x => x.player);
                });

            migrationBuilder.CreateTable(
                name: "flappy_ranked_duels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WhenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    PlayerOne = table.Column<string>(type: "text", nullable: false),
                    PlayerTwo = table.Column<string>(type: "text", nullable: false),
                    Outcome = table.Column<int>(type: "integer", nullable: false),
                    PlayerOneBefore = table.Column<double>(type: "double precision", nullable: false),
                    PlayerOneAfter = table.Column<double>(type: "double precision", nullable: false),
                    PlayerTwoBefore = table.Column<double>(type: "double precision", nullable: false),
                    PlayerTwoAfter = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("flappy_ranked_duels_pkey", x => x.Id);
                    table.CheckConstraint("flappy_ranked_duels_Outcome_check", "\"Outcome\" BETWEEN 0 AND 4");
                });

            migrationBuilder.CreateTable(
                name: "flappy_ratings",
                columns: table => new
                {
                    Name = table.Column<string>(type: "text", nullable: false),
                    Rating = table.Column<double>(type: "double precision", nullable: false),
                    Rd = table.Column<double>(type: "double precision", nullable: false),
                    Vol = table.Column<double>(type: "double precision", nullable: false),
                    Games = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("flappy_ratings_pkey", x => x.Name);
                });

            migrationBuilder.CreateTable(
                name: "flappy_scores",
                columns: table => new
                {
                    Mode = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Score = table.Column<int>(type: "integer", nullable: false),
                    WhenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("flappy_scores_pkey", x => new { x.Mode, x.Name });
                });

            migrationBuilder.CreateTable(
                name: "flappy_settings",
                columns: table => new
                {
                    player = table.Column<string>(type: "text", nullable: false),
                    Music = table.Column<int>(type: "integer", nullable: false),
                    Sfx = table.Column<int>(type: "integer", nullable: false),
                    Fps = table.Column<bool>(type: "boolean", nullable: false),
                    LiveScores = table.Column<bool>(type: "boolean", nullable: false),
                    FlapSounds = table.Column<bool>(type: "boolean", nullable: false),
                    Muted = table.Column<bool>(type: "boolean", nullable: false),
                    OtherFlapSounds = table.Column<bool>(type: "boolean", nullable: false),
                    HideRankedHistory = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    ChangelogReadId = table.Column<long>(type: "bigint", nullable: true, defaultValue: 0L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("flappy_settings_pkey", x => x.player);
                });

            migrationBuilder.CreateTable(
                name: "flappy_stats",
                columns: table => new
                {
                    singleton = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    flaps = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("flappy_stats_pkey", x => x.singleton);
                    table.CheckConstraint("flappy_stats_singleton_check", "singleton");
                });

            migrationBuilder.CreateTable(
                name: "flappy_store_state",
                columns: table => new
                {
                    name = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("flappy_store_state_pkey", x => x.name);
                });

            migrationBuilder.CreateTable(
                name: "flappy_sessions",
                columns: table => new
                {
                    account = table.Column<string>(type: "text", nullable: false),
                    position = table.Column<long>(type: "bigint", nullable: false),
                    TokenHash = table.Column<string>(type: "text", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("flappy_sessions_pkey", x => new { x.account, x.position });
                    table.ForeignKey(
                        name: "flappy_sessions_account_fkey",
                        column: x => x.account,
                        principalTable: "flappy_accounts",
                        principalColumn: "Name",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "flappy_ranked_duels_player_one",
                table: "flappy_ranked_duels",
                columns: new[] { "PlayerOne", "WhenUtc", "Id" },
                descending: new[] { false, true, true });

            migrationBuilder.CreateIndex(
                name: "flappy_ranked_duels_player_two",
                table: "flappy_ranked_duels",
                columns: new[] { "PlayerTwo", "WhenUtc", "Id" },
                descending: new[] { false, true, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            throw new NotSupportedException("Genesis is the adoption floor. Restore a verified database backup to recover pre-Genesis data.");
    }
}
