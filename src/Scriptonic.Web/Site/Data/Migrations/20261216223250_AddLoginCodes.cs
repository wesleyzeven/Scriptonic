using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scriptonic.Web.Site.Data.Migrations;

/// <inheritdoc />
public partial class _20261216223250_AddLoginCodes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "LoginCodes",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Email = table.Column<string>(type: "TEXT", maxLength: 320, nullable: false),
                CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                ExpiresUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                CodeHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                Salt = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                Attempts = table.Column<int>(type: "INTEGER", nullable: false),
                UsedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                VerifiedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                RelationId = table.Column<long>(type: "INTEGER", nullable: true),
                RequestIp = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LoginCodes", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_LoginCodes_CreatedUtc",
            table: "LoginCodes",
            column: "CreatedUtc");

        migrationBuilder.CreateIndex(
            name: "IX_LoginCodes_Email_CreatedUtc",
            table: "LoginCodes",
            columns: new[] { "Email", "CreatedUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_LoginCodes_RequestIp_CreatedUtc",
            table: "LoginCodes",
            columns: new[] { "RequestIp", "CreatedUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "LoginCodes");
    }
}
