using ECommerce.Repository.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace ECommerce.Repository.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261225000500_AddStorefrontTheme")]
public partial class AddStorefrontTheme : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.CreateTable("StorefrontThemes",
            table => new {
                Id = table.Column<int>(type: "integer", nullable: false),
                Version = table.Column<Guid>(type: "uuid", nullable: false),
                PublishedVersion = table.Column<Guid>(type: "uuid", nullable: true),
                ActiveMode = table.Column<string>(type: "text", nullable: false),
                DraftColors = table.Column<string>(type: "jsonb", nullable: false),
                PublishedColors = table.Column<string>(type: "jsonb", nullable: false),
                PublishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_StorefrontThemes", x => x.Id));
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("StorefrontThemes");
}
