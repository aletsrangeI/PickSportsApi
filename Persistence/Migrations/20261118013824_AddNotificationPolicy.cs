using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNotificationPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "NotificationInboxItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    Category = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    GroupKey = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    QuinielaId = table.Column<int>(type: "integer", nullable: true),
                    QuinielaIdsCsv = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Message = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Url = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    DataJson = table.Column<string>(type: "text", nullable: true),
                    PushState = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    DecisionReason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    PushedUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ReadUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    DateLocal = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NotificationInboxItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NotificationInboxItems_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NotificationPreferences",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    Preset = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ModeDeadline = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ModeWeekOpen = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ModeStandings = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ModeRoundup = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ModeResult = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ModeSocial = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    QuietHoursEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    QuietStartMinute = table.Column<int>(type: "integer", nullable: false),
                    QuietEndMinute = table.Column<int>(type: "integer", nullable: false),
                    DailyCap = table.Column<int>(type: "integer", nullable: false),
                    DigestHourMinute = table.Column<int>(type: "integer", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NotificationPreferences", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NotificationPreferences_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "QuinielaNotificationSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    QuinielaId = table.Column<int>(type: "integer", nullable: false),
                    Level = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuinielaNotificationSettings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QuinielaNotificationSettings_Quinielas_QuinielaId",
                        column: x => x.QuinielaId,
                        principalTable: "Quinielas",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_QuinielaNotificationSettings_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NotificationInboxItems_UserId_Category_DateLocal",
                table: "NotificationInboxItems",
                columns: new[] { "UserId", "Category", "DateLocal" });

            migrationBuilder.CreateIndex(
                name: "IX_NotificationInboxItems_UserId_GroupKey",
                table: "NotificationInboxItems",
                columns: new[] { "UserId", "GroupKey" });

            migrationBuilder.CreateIndex(
                name: "IX_NotificationInboxItems_UserId_PushState_CreatedUtc",
                table: "NotificationInboxItems",
                columns: new[] { "UserId", "PushState", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_NotificationInboxItems_UserId_ReadUtc_CreatedUtc",
                table: "NotificationInboxItems",
                columns: new[] { "UserId", "ReadUtc", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_NotificationPreferences_UserId",
                table: "NotificationPreferences",
                column: "UserId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QuinielaNotificationSettings_QuinielaId",
                table: "QuinielaNotificationSettings",
                column: "QuinielaId");

            migrationBuilder.CreateIndex(
                name: "IX_QuinielaNotificationSettings_UserId_QuinielaId",
                table: "QuinielaNotificationSettings",
                columns: new[] { "UserId", "QuinielaId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NotificationInboxItems");

            migrationBuilder.DropTable(
                name: "NotificationPreferences");

            migrationBuilder.DropTable(
                name: "QuinielaNotificationSettings");
        }
    }
}
