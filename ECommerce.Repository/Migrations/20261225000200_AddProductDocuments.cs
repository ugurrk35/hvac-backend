using ECommerce.Repository.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace ECommerce.Repository.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261225000200_AddProductDocuments")]
public partial class AddProductDocuments : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ProductDocuments",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProductId = table.Column<int>(type: "integer", nullable: false),
                Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                DocumentType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                SortOrder = table.Column<int>(type: "integer", nullable: false),
                IsPublished = table.Column<bool>(type: "boolean", nullable: false),
                LinkUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                MimeType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                FileBytes = table.Column<byte[]>(type: "bytea", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductDocuments", x => x.Id);
                table.ForeignKey("FK_ProductDocuments_Products_ProductId", x => x.ProductId, "Products", "Id", onDelete: ReferentialAction.Cascade);
            });
        migrationBuilder.CreateIndex("IX_ProductDocuments_ProductId_SortOrder", "ProductDocuments", new[] { "ProductId", "SortOrder" });
    }
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("ProductDocuments");
}
