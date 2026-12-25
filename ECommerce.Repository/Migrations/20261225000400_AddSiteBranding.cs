using ECommerce.Repository.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace ECommerce.Repository.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261225000400_AddSiteBranding")]
public partial class AddSiteBranding : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.CreateTable("SiteBrandings",
            table => new {
                Id = table.Column<int>(type: "integer", nullable: false),
                Version = table.Column<Guid>(type: "uuid", nullable: false),
                LogoPng = table.Column<byte[]>(type: "bytea", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_SiteBrandings", x => x.Id));
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("SiteBrandings");
}
