using System.Text;
using System.Text.Json;
using ECommerce.API.Controllers;
using ECommerce.API.Controllers.Admin;
using ECommerce.API.Helper;
using ECommerce.Domain.Entity;
using ECommerce.Domain.Interfaces;
using ECommerce.Repository.Data;
using equals.Domain.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Moq;
using Npgsql;
using Xunit;

namespace ECommerce.Tests.Documents;

public sealed class ProductDocumentTests
{
    public sealed class IsolatedProductDocumentsFactAttribute : FactAttribute
    {
        public IsolatedProductDocumentsFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HVAC_DOCUMENT_TEST_DATABASE")))
                Skip = "Requires isolated local PostgreSQL.";
        }
    }
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\n%%EOF\n");
    private static FormFile File(byte[] bytes, string mime = "application/pdf") => new(new MemoryStream(bytes), 0, bytes.Length, "file", "../../untrusted.pdf")
        { Headers = new HeaderDictionary(), ContentType = mime };

    [Theory]
    [InlineData("http://example.com/file.pdf")]
    [InlineData("https://127.0.0.1/a.pdf")]
    [InlineData("https://foo.local/a.pdf")]
    [InlineData("https://user@example.com/a.pdf")]
    [InlineData("javascript:alert(1)")]
    [InlineData("//example.com/a.pdf")]
    [InlineData("https://example.com:9999/a.pdf")]
    public void UnsafeUrlsRejected(string url) => Assert.Null(ProductDocumentFile.SafeManufacturerUrl(url));

    [Fact]
    public async Task RejectsMislabeledOversizedAndMalformedFiles()
    {
        Assert.NotNull(await ProductDocumentFile.ReadAsync(File(Pdf), default));
        Assert.Null(await ProductDocumentFile.ReadAsync(File(Encoding.UTF8.GetBytes("<script>alert(1)</script>")), default));
        Assert.Null(await ProductDocumentFile.ReadAsync(File(Pdf, "image/png"), default));
        Assert.Null(await ProductDocumentFile.ReadAsync(File(new byte[10*1024*1024+1]), default));
        Assert.Null(await ProductDocumentFile.ReadAsync(File(Encoding.ASCII.GetBytes("%PDF-1.4\ninvalid")), default));
        Assert.Equal("Admin", typeof(AdminLinkedProductDocumentsController).GetCustomAttributes(typeof(AuthorizeAttribute), false).Cast<AuthorizeAttribute>().Single().Roles);
    }

    static JsonElement Data(IActionResult result) => JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(result).Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)).GetProperty("data");

    [IsolatedProductDocumentsFact]
    public async Task PostgreSqlThreeKinds_PublishOrderAndBoundAccess()
    {
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("HVAC_DOCUMENT_TEST_DATABASE"));
        Assert.Equal("127.0.0.1", cs.Host);
        Assert.StartsWith("hvac_doc_test_", cs.Database);
        Assert.True(cs.Port >= 20000);
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(cs.ConnectionString).Options;
        var user = new Mock<ICurrentUserService>(); user.SetupGet(x => x.UserId).Returns("qa");
        var clock = new Mock<IDateTime>(); clock.SetupGet(x => x.Now).Returns(() => DateTime.UtcNow);
        await using var db = new ApplicationDbContext(options, user.Object, clock.Object);
        Assert.Contains("20261225000200_AddProductDocuments", db.Database.GetMigrations());
        Assert.False(db.Database.HasPendingModelChanges());
        await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync("DROP TABLE \"ProductDocuments\"");
        var migration = new ECommerce.Repository.Migrations.AddProductDocuments();
        foreach (var command in db.GetService<IMigrationsSqlGenerator>().Generate(migration.UpOperations, db.Model))
            await db.Database.ExecuteSqlRawAsync(command.CommandText);
        var cat = new ECommerce.Domain.Entity.Category { Name = "QA", Slug = "qa", Description = "", IsActive = true, MetaTitle = "", MetaDescription = "", MetaKeywords = "", CanonicalUrl = "", OgTitle = "", OgDescription = "", OgImage = "" };
        db.Add(cat); await db.SaveChangesAsync();
        Product NewProduct(int i) => new()
        {
            Name = $"QA {i}", Slug = $"qa-{i}", SKU = $"qa-{i}", ShortDescription = "", Description = "", BasePrice = 100,
            Brand = "QA", MetaTitle = "", MetaDescription = "", MetaKeywords = "", CanonicalUrl = "", OgTitle = "", OgDescription = "", OgImage = "", GTIN = "", MPN = "",
            CategoryId = cat.Id, RowVersion = [1], Quantity = 1, IsPublished = i == 1, IsActive = true
        };
        var product = NewProduct(1); var draft = NewProduct(2); db.AddRange(product,draft); await db.SaveChangesAsync();
        var manager = new AdminLinkedProductDocumentsController(db);
        var storefront = new HvacProductDocumentsController(db) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        Assert.Empty(Data(await storefront.List(product.Id)).EnumerateArray());
        Assert.IsType<NotFoundResult>(await storefront.List(draft.Id));
        Assert.IsType<BadRequestObjectResult>(await manager.Add(product.Id,"Bad","brochure",0,true,false,null,File(Pdf),default));
        Assert.IsType<BadRequestObjectResult>(await manager.Add(product.Id,"Bad","brochure",0,true,true,"https://manufacturer.example/a.pdf",File(Pdf),default));
        Assert.IsType<BadRequestObjectResult>(await manager.Add(product.Id,"Bad","unknown",0,true,true,null,File(Pdf),default));
        var brochure = Data(await manager.Add(product.Id,"Brochure","brochure",10,true,true,null,File(Pdf),default)).GetProperty("id").GetGuid();
        var manual = Data(await manager.Add(product.Id,"Manual","manual",5,true,true,null,File(Pdf),default)).GetProperty("id").GetGuid();
        var info = Data(await manager.Add(product.Id,"Form","product-information",20,false,true,"https://manufacturer.example/form.pdf",null,default)).GetProperty("id").GetGuid();
        var privateDoc = Data(await manager.Add(draft.Id,"Private","brochure",1,true,true,null,File(Pdf),default)).GetProperty("id").GetGuid();
        Assert.Equal(3, Data(await manager.List(product.Id)).GetArrayLength());
        Assert.Equal(new[] { manual, brochure }, Data(await storefront.List(product.Id)).EnumerateArray().Select(x => x.GetProperty("id").GetGuid()));
        Assert.IsType<NotFoundResult>(await storefront.Download(privateDoc));
        var download = Assert.IsType<FileContentResult>(await storefront.Download(manual));
        Assert.Equal(Pdf, download.FileContents); Assert.Equal("application/pdf", download.ContentType);
        Assert.EndsWith(".pdf", download.FileDownloadName); Assert.DoesNotContain("untrusted", download.FileDownloadName);
        Assert.Equal("nosniff", storefront.Response.Headers["X-Content-Type-Options"]);
        Assert.IsType<NotFoundResult>(await manager.Update(draft.Id, manual,new("Wrong","manual",0,true)));
        Assert.IsType<NotFoundResult>(await manager.Remove(draft.Id, manual));
        await manager.Update(product.Id, info,new("Approved form","product-information",0,true));
        var list = Data(await storefront.List(product.Id));
        Assert.Equal(new[] { info, manual, brochure }, list.EnumerateArray().Select(x => x.GetProperty("id").GetGuid()));
        Assert.Equal("https://manufacturer.example/form.pdf", list[0].GetProperty("url").GetString());
        product.IsPublished = false; await db.SaveChangesAsync();
        Assert.IsType<NotFoundResult>(await storefront.Download(manual));
        Assert.IsType<NotFoundResult>(await storefront.List(product.Id));
        product.IsPublished = true; await db.SaveChangesAsync();
        Assert.IsType<NoContentResult>(await manager.Remove(product.Id, manual));
        Assert.IsType<NotFoundResult>(await storefront.Download(manual));
        Assert.Equal(2, Data(await storefront.List(product.Id)).GetArrayLength());
    }
}
