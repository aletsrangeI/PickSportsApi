using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCardUses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CardPacks_QuinielaId_MemberId_WeekId",
                table: "CardPacks");

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "CardPacks",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "WEEK");

            migrationBuilder.CreateTable(
                name: "CardUses",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    QuinielaId = table.Column<int>(type: "integer", nullable: false),
                    MemberId = table.Column<int>(type: "integer", nullable: false),
                    WeekId = table.Column<int>(type: "integer", nullable: false),
                    MemberCardId = table.Column<int>(type: "integer", nullable: false),
                    EffectKey = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    MatchId = table.Column<int>(type: "integer", nullable: true),
                    SelectionJson = table.Column<string>(type: "text", nullable: false),
                    InfoJson = table.Column<string>(type: "text", nullable: true),
                    GapAtUse = table.Column<int>(type: "integer", nullable: false),
                    UsedAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    Points = table.Column<int>(type: "integer", nullable: true),
                    Created = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: false),
                    LastModified = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    LastModifiedBy = table.Column<string>(type: "text", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CardUses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CardUses_Matches_MatchId",
                        column: x => x.MatchId,
                        principalTable: "Matches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CardUses_MemberCards_MemberCardId",
                        column: x => x.MemberCardId,
                        principalTable: "MemberCards",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CardUses_QuinielaMembers_MemberId",
                        column: x => x.MemberId,
                        principalTable: "QuinielaMembers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CardUses_Quinielas_QuinielaId",
                        column: x => x.QuinielaId,
                        principalTable: "Quinielas",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CardUses_Weeks_WeekId",
                        column: x => x.WeekId,
                        principalTable: "Weeks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CardPacks_QuinielaId_MemberId_WeekId_Kind",
                table: "CardPacks",
                columns: new[] { "QuinielaId", "MemberId", "WeekId", "Kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CardUses_MatchId",
                table: "CardUses",
                column: "MatchId");

            migrationBuilder.CreateIndex(
                name: "IX_CardUses_MemberCardId",
                table: "CardUses",
                column: "MemberCardId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CardUses_MemberId",
                table: "CardUses",
                column: "MemberId");

            migrationBuilder.CreateIndex(
                name: "IX_CardUses_QuinielaId_MemberId_WeekId",
                table: "CardUses",
                columns: new[] { "QuinielaId", "MemberId", "WeekId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CardUses_QuinielaId_WeekId",
                table: "CardUses",
                columns: new[] { "QuinielaId", "WeekId" });

            migrationBuilder.CreateIndex(
                name: "IX_CardUses_WeekId",
                table: "CardUses",
                column: "WeekId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CardUses");

            migrationBuilder.DropIndex(
                name: "IX_CardPacks_QuinielaId_MemberId_WeekId_Kind",
                table: "CardPacks");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "CardPacks");

            migrationBuilder.CreateIndex(
                name: "IX_CardPacks_QuinielaId_MemberId_WeekId",
                table: "CardPacks",
                columns: new[] { "QuinielaId", "MemberId", "WeekId" },
                unique: true);
        }
    }
}
