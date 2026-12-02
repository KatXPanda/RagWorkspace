using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using RagWorkspace.Data;

#nullable disable

namespace RagWorkspace.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261120120000_AddAuthenticationFields")]
public partial class AddAuthenticationFields : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "PasswordHash", table: "Users", type: "nvarchar(500)", maxLength: 500, nullable: false, defaultValue: "");
        migrationBuilder.AddColumn<bool>(name: "IsActive", table: "Users", type: "bit", nullable: false, defaultValue: true);
        migrationBuilder.AddColumn<bool>(name: "IsAdmin", table: "Users", type: "bit", nullable: false, defaultValue: false);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "PasswordHash", table: "Users");
        migrationBuilder.DropColumn(name: "IsActive", table: "Users");
        migrationBuilder.DropColumn(name: "IsAdmin", table: "Users");
    }
}
