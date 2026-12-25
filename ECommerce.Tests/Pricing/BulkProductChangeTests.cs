using System.Text.Json;
using ECommerce.Domain.Entity;
using ECommerce.Domain.Interfaces;
using ECommerce.Repository.Data;
using ECommerce.Repository.Repo;
using ECommerce.Service.Concrete;
using ECommerce.Service.Dtos.ProductDtos;
using equals.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Moq;
using Npgsql;
using Xunit;

namespace ECommerce.Tests.Pricing;

public sealed class BulkProductChangeTests
{
    public sealed class IsolatedPostgresFactAttribute : FactAttribute
    {
        public IsolatedPostgresFactAttribute() { if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HVAC_BULK_TEST_DATABASE"))) Skip = "Run with the isolated HVAC PostgreSQL fixture."; }
    }
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("{\"filter\":{\"search\":\"one\"},\"expectedCount\":1,\"basePrice\":20}")]
    [InlineData("{\"filter\":{\"searchTerm\":\"one\",\"unknown\":true},\"expectedCount\":1,\"basePrice\":20}")]
    [InlineData("{\"filter\":{\"searchTerm\":\"one\"},\"expectedCount\":1,\"basePrice\":20,\"unexpected\":1}")]
    public void UnknownJsonFieldsFailClosed(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<BulkUpdateProductsByFilterDto>(json, JsonOptions));

    [Theory]
    [InlineData("{\"filter\":{},\"expectedCount\":1,\"basePrice\":20}")]
    [InlineData("{\"filter\":{\"searchTerm\":\"   \"},\"expectedCount\":1,\"basePrice\":20}")]
    [InlineData("{\"filter\":{\"searchTerm\":\"one\"},\"expectedCount\":0,\"basePrice\":20}")]
    [InlineData("{\"filter\":{\"searchTerm\":\"one\"},\"expectedCount\":501,\"basePrice\":20}")]
    [InlineData("{\"filter\":{\"minPrice\":50,\"maxPrice\":1},\"expectedCount\":1,\"basePrice\":20}")]
    [InlineData("{\"filter\":{\"categoryId\":0},\"expectedCount\":1,\"basePrice\":20}")]
    [InlineData("{\"filter\":{\"searchTerm\":\"one\"},\"expectedCount\":1,\"basePrice\":0}")]
    public void EmptyAndInvalidFiltersOrChangesFailClosed(string json) =>
        Assert.False(JsonSerializer.Deserialize<BulkUpdateProductsByFilterDto>(json, JsonOptions)!.IsValid());

    [IsolatedPostgresFact]
    public async Task RealPostgresql_OneOf242_StalePreview_CombinedFilters_AtomicAudit_AndLimits()
    {
        var raw = Environment.GetEnvironmentVariable("HVAC_BULK_TEST_DATABASE");
        if (string.IsNullOrWhiteSpace(raw)) throw new InvalidOperationException("An isolated HVAC_BULK_TEST_DATABASE is required for this acceptance test.");
        var cs = new NpgsqlConnectionStringBuilder(raw);
        Assert.Equal("127.0.0.1", cs.Host);
        Assert.StartsWith("hvac_bulk_test_", cs.Database);
        Assert.True(cs.Port >= 20000);
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(cs.ConnectionString).Options;
        var user = new Mock<ICurrentUserService>();
        user.SetupGet(x => x.UserId).Returns("local-qa-admin");
        var clock = new Mock<IDateTime>();
        clock.SetupGet(x => x.Now).Returns(() => DateTime.UtcNow);
        await using var db = new ApplicationDbContext(options, user.Object, clock.Object);
        Assert.Contains("20261225000100_AddProductBulkChangeAudit", db.Database.GetMigrations());
        Assert.False(db.Database.HasPendingModelChanges());
        await db.Database.EnsureCreatedAsync();
        // Exercise the actual new migration on the empty, exclusively owned fixture audit table.
        await db.Database.ExecuteSqlRawAsync("DROP TABLE \"ProductBulkChangeAudits\"");
        var migration = new ECommerce.Repository.Migrations.AddProductBulkChangeAudit();
        foreach (var command in db.GetService<IMigrationsSqlGenerator>().Generate(migration.UpOperations, db.Model))
            await db.Database.ExecuteSqlRawAsync(command.CommandText);

        var category = new ECommerce.Domain.Entity.Category { Name = "A", Slug = "a", Description = "", IsActive = true, MetaTitle = "", MetaDescription = "", MetaKeywords = "", CanonicalUrl = "", OgTitle = "", OgDescription = "", OgImage = "" };
        var otherCategory = new ECommerce.Domain.Entity.Category { Name = "B", Slug = "b", Description = "", IsActive = true, MetaTitle = "", MetaDescription = "", MetaKeywords = "", CanonicalUrl = "", OgTitle = "", OgDescription = "", OgImage = "" };
        db.Categories.AddRange(category, otherCategory);
        await db.SaveChangesAsync();
        Product Create(int i) => new()
        {
            Name = i == 1 ? "unique-one" : $"ordinary-{i}", Slug = $"product-{i}", SKU = $"SKU-{i}",
            ShortDescription = "", Description = "", TechnicalDetails = "", DeliveryInstallationDetails = "",
            DocumentsDetails = "", BasePrice = 100, DiscountPrice = 90, Quantity = 5, Brand = i == 1 ? "UniqueBrand" : "OtherBrand",
            MetaTitle = "", MetaDescription = "", MetaKeywords = "", CanonicalUrl = "", OgTitle = "", OgDescription = "", OgImage = "", GTIN = "", MPN = "", IsPublished = true, IsActive = true, CategoryId = i == 1 ? category.Id : otherCategory.Id, RowVersion = [1]
        };
        var products = Enumerable.Range(1, 242).Select(Create).ToArray();
        db.Products.AddRange(products);
        await db.SaveChangesAsync();
        db.ProductAttributeCombinations.AddRange(products.Select(p => new ProductAttributeCombination
        {
            ProductId = p.Id, Sku = p.SKU + "-v", Price = 110, Quantity = 5, IsActive = true
        }));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var service = new ProductService(new ProductRepository(db), new Mock<IUnitOfWork>().Object, db);
        var change = new BulkProductChangeService(db, service);
        const string actor = "local-qa-admin";
        BulkUpdateProductsByFilterDto Request(string search = "unique-one", int count = 1) => new()
        {
            Filter = new() { SearchTerm = search }, BasePrice = 125, Quantity = 7, ExpectedCount = count
        };
        var request = Request();
        Assert.Equal(400, (await change.RunAsync(request, actor, true)).Status);
        Assert.Equal(409, (await change.RunAsync(Request(count: 2), actor, false)).Status);
        Assert.Equal(404, (await change.RunAsync(Request("not-here"), actor, false)).Status);
        Assert.Equal(404, (await change.RunAsync(Request("%"), actor, false)).Status);
        request.Filter!.CategoryId = category.Id; request.Filter.Brand = "UniqueBrand";
        request.Filter.InStock = true; request.Filter.IsPublished = true; request.Filter.MinPrice = 80; request.Filter.MaxPrice = 100;
        var preview = await change.RunAsync(request, actor, false);
        Assert.Equal(200, preview.Status);
        Assert.Equal(products[0].Id, Assert.Single(preview.Preview!.Products).Id);
        Assert.Equal(0, await db.ProductBulkChangeAudits.CountAsync());
        request.PreviewFingerprint = preview.Preview.Fingerprint;
        db.ChangeTracker.Clear();
        await using (var concurrent = new ApplicationDbContext(options, user.Object, clock.Object))
        {
            var target = await concurrent.Products.SingleAsync(p => p.Id == products[0].Id);
            target.Quantity = 6;
            await concurrent.SaveChangesAsync();
        }
        Assert.Equal(409, (await change.RunAsync(request, actor, true)).Status);
        db.ChangeTracker.Clear();
        Assert.Equal(0, await db.ProductBulkChangeAudits.CountAsync());
        var refreshed = await change.RunAsync(request, actor, false);
        request.PreviewFingerprint = refreshed.Preview!.Fingerprint;
        db.ChangeTracker.Clear();
        // Different actor or requested price invalidates the preview.
        Assert.Equal(409, (await change.RunAsync(request, "other-admin", true)).Status);
        db.ChangeTracker.Clear();
        request.BasePrice = 126;
        Assert.Equal(409, (await change.RunAsync(request, actor, true)).Status);
        db.ChangeTracker.Clear();
        request.BasePrice = 125;
        var applied = await change.RunAsync(request, actor, true);
        Assert.Equal(200, applied.Status);
        Assert.NotNull(applied.AuditId);
        db.ChangeTracker.Clear();
        var rows = await db.Products.OrderBy(p => p.Id).ToArrayAsync();
        Assert.Equal(125, rows[0].BasePrice); Assert.Null(rows[0].DiscountPrice); Assert.Equal(7, rows[0].Quantity);
        Assert.All(rows.Skip(1), p => { Assert.Equal(100, p.BasePrice); Assert.Equal(90, p.DiscountPrice); Assert.Equal(5, p.Quantity); });
        var variants = await db.ProductAttributeCombinations.OrderBy(c => c.ProductId).ToArrayAsync();
        Assert.Equal(135, variants[0].Price); Assert.All(variants.Skip(1), v => Assert.Equal(110, v.Price));
        var audit = Assert.Single(await db.ProductBulkChangeAudits.ToArrayAsync());
        Assert.Equal(actor, audit.ActorId);
        using var journal = JsonDocument.Parse(audit.ChangesJson);
        Assert.Equal(1, journal.RootElement.GetProperty("before").GetArrayLength());
        Assert.Equal(100, journal.RootElement.GetProperty("before")[0].GetProperty("BasePrice").GetDecimal());
        Assert.Equal(125, journal.RootElement.GetProperty("after")[0].GetProperty("BasePrice").GetDecimal());
        Assert.Equal(409, (await change.RunAsync(request, actor, true)).Status);
        db.ChangeTracker.Clear();

        // Simulate an unavailable audit write: the product and variant update must roll back.
        var rollback = new BulkUpdateProductsByFilterDto { Filter = new() { SearchTerm = "unique-one" }, BasePrice = 140, ExpectedCount = 1 };
        var rollbackPreview = await change.RunAsync(rollback, actor, false);
        rollback.PreviewFingerprint = rollbackPreview.Preview!.Fingerprint;
        db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"ProductBulkChangeAudits\" ADD CONSTRAINT qa_reject_new_audit CHECK (\"Id\" = '" + audit.Id + "')");
        await Assert.ThrowsAsync<DbUpdateException>(() => change.RunAsync(rollback, actor, true));
        db.ChangeTracker.Clear();
        Assert.Equal(125, (await db.Products.SingleAsync(p => p.Id == products[0].Id)).BasePrice);
        Assert.Equal(135, (await db.ProductAttributeCombinations.SingleAsync(v => v.ProductId == products[0].Id)).Price);
        Assert.Equal(1, await db.ProductBulkChangeAudits.CountAsync());
        db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"ProductBulkChangeAudits\" DROP CONSTRAINT qa_reject_new_audit");

        // >500 targets must be denied even when the admin submits a count within bounds.
        db.Products.AddRange(Enumerable.Range(243, 259).Select(Create));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var broad = new BulkUpdateProductsByFilterDto { Filter = new() { IsPublished = true }, BasePrice = 130, ExpectedCount = 500 };
        Assert.Equal(400, (await change.RunAsync(broad, actor, false)).Status);
        Assert.Equal(501, await db.Products.CountAsync());
        Assert.Equal(1, await db.ProductBulkChangeAudits.CountAsync());
    }
}
