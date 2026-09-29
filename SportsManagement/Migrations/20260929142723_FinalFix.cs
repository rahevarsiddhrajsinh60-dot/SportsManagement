using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SportsManagement.Migrations
{
    /// <inheritdoc />
    public partial class FinalFix : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 1. SIRF MATCHES TABLE BANEGI (Jo database me missing thi)
            migrationBuilder.CreateTable(
                name: "Matches",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TournamentName = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Sport = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    MatchDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Venue = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TeamA = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TeamB = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TeamAScore = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TeamBScore = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Winner = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ResultDescription = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Status = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Matches", x => x.Id);
                });

            // 2. PLAYERS TABLE ME NAYE REGISTRATION COLUMNS SAFELY ADD HONGE
            migrationBuilder.Sql(@"
                IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Players]') AND name = 'Mobile')
                BEGIN
                    ALTER TABLE [Players] ADD [Mobile] nvarchar(max) NULL;
                    ALTER TABLE [Players] ADD [DateOfBirth] datetime2 NULL;
                    ALTER TABLE [Players] ADD [Gender] nvarchar(max) NULL;
                    ALTER TABLE [Players] ADD [Sport] nvarchar(max) NULL;
                    ALTER TABLE [Players] ADD [Password] nvarchar(max) NULL;
                    ALTER TABLE [Players] ADD [Role] nvarchar(max) NULL;
                END
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Matches");
        }
    }
}