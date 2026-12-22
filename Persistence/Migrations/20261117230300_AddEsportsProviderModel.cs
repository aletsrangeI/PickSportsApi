using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEsportsProviderModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Seasons_LeagueId_Year_SeasonType",
                table: "Seasons");

            migrationBuilder.AddColumn<string>(
                name: "Label",
                table: "Weeks",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StageId",
                table: "Weeks",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ProviderSerieId",
                table: "Seasons",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BestOf",
                table: "Matches",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "Provider",
                table: "Leagues",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "ESPN");

            migrationBuilder.AddColumn<long>(
                name: "ProviderLeagueId",
                table: "Leagues",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CompetitionStages",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SeasonId = table.Column<int>(type: "integer", nullable: false),
                    ProviderTournamentId = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Order = table.Column<int>(type: "integer", nullable: false),
                    FirstMatchUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    LastMatchUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    HasBracket = table.Column<bool>(type: "boolean", nullable: false),
                    Created = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: false),
                    LastModified = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    LastModifiedBy = table.Column<string>(type: "text", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CompetitionStages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CompetitionStages_Seasons_SeasonId",
                        column: x => x.SeasonId,
                        principalTable: "Seasons",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProviderSyncStates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Provider = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    LastModifiedCutoffUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    LastRunUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Created = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: false),
                    LastModified = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    LastModifiedBy = table.Column<string>(type: "text", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProviderSyncStates", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Weeks_SeasonId_StageId",
                table: "Weeks",
                columns: new[] { "SeasonId", "StageId" });

            migrationBuilder.CreateIndex(
                name: "IX_Weeks_SeasonId_StageId_Label",
                table: "Weeks",
                columns: new[] { "SeasonId", "StageId", "Label" },
                unique: true,
                filter: "\"StageId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Weeks_StageId",
                table: "Weeks",
                column: "StageId");

            migrationBuilder.CreateIndex(
                name: "IX_Seasons_LeagueId_ProviderSerieId",
                table: "Seasons",
                columns: new[] { "LeagueId", "ProviderSerieId" },
                unique: true,
                filter: "\"ProviderSerieId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Seasons_LeagueId_Year_SeasonType",
                table: "Seasons",
                columns: new[] { "LeagueId", "Year", "SeasonType" },
                unique: true,
                filter: "\"ProviderSerieId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Leagues_Provider_ProviderLeagueId",
                table: "Leagues",
                columns: new[] { "Provider", "ProviderLeagueId" },
                unique: true,
                filter: "\"ProviderLeagueId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CompetitionStages_SeasonId_ProviderTournamentId",
                table: "CompetitionStages",
                columns: new[] { "SeasonId", "ProviderTournamentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProviderSyncStates_Provider",
                table: "ProviderSyncStates",
                column: "Provider",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Weeks_CompetitionStages_StageId",
                table: "Weeks",
                column: "StageId",
                principalTable: "CompetitionStages",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Weeks_CompetitionStages_StageId",
                table: "Weeks");

            migrationBuilder.DropTable(
                name: "CompetitionStages");

            migrationBuilder.DropTable(
                name: "ProviderSyncStates");

            migrationBuilder.DropIndex(
                name: "IX_Weeks_SeasonId_StageId",
                table: "Weeks");

            migrationBuilder.DropIndex(
                name: "IX_Weeks_SeasonId_StageId_Label",
                table: "Weeks");

            migrationBuilder.DropIndex(
                name: "IX_Weeks_StageId",
                table: "Weeks");

            migrationBuilder.DropIndex(
                name: "IX_Seasons_LeagueId_ProviderSerieId",
                table: "Seasons");

            migrationBuilder.DropIndex(
                name: "IX_Seasons_LeagueId_Year_SeasonType",
                table: "Seasons");

            migrationBuilder.DropIndex(
                name: "IX_Leagues_Provider_ProviderLeagueId",
                table: "Leagues");

            migrationBuilder.DropColumn(
                name: "Label",
                table: "Weeks");

            migrationBuilder.DropColumn(
                name: "StageId",
                table: "Weeks");

            migrationBuilder.DropColumn(
                name: "ProviderSerieId",
                table: "Seasons");

            migrationBuilder.DropColumn(
                name: "BestOf",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "Provider",
                table: "Leagues");

            migrationBuilder.DropColumn(
                name: "ProviderLeagueId",
                table: "Leagues");

            migrationBuilder.CreateIndex(
                name: "IX_Seasons_LeagueId_Year_SeasonType",
                table: "Seasons",
                columns: new[] { "LeagueId", "Year", "SeasonType" },
                unique: true);
        }
    }
}
