using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SportsManagement.Migrations
{
    /// <inheritdoc />
    public partial class SyncModelChanges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Coaches.Password: sirf tab jodo jab pehle se na ho
            migrationBuilder.Sql(@"
IF COL_LENGTH(N'Coaches', N'Password') IS NULL
    ALTER TABLE [Coaches] ADD [Password] nvarchar(max) NULL;");

            // SportCategories: sirf tab banao jab table pehle se na ho
            migrationBuilder.Sql(@"
IF OBJECT_ID(N'[SportCategories]', N'U') IS NULL
BEGIN
    CREATE TABLE [SportCategories] (
        [Id] int NOT NULL IDENTITY,
        [Name] nvarchar(60) NOT NULL,
        [IconClass] nvarchar(50) NOT NULL,
        [AccentColor] nvarchar(20) NOT NULL,
        [ParticipationMode] nvarchar(30) NOT NULL,
        [DefaultWinPoints] int NOT NULL,
        [StatMetrics] nvarchar(250) NOT NULL,
        [Description] nvarchar(300) NULL,
        [IsActive] bit NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_SportCategories] PRIMARY KEY ([Id])
    );
END");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF OBJECT_ID(N'[SportCategories]', N'U') IS NOT NULL
    DROP TABLE [SportCategories];");

            migrationBuilder.Sql(@"
IF COL_LENGTH(N'Coaches', N'Password') IS NOT NULL
    ALTER TABLE [Coaches] DROP COLUMN [Password];");
        }
    }
}