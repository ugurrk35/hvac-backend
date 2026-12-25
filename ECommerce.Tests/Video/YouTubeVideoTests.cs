using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using ECommerce.Domain.Entity;
using ECommerce.Domain.Interfaces;
using ECommerce.Repository.Data;
using ECommerce.Service.Dtos.ProductDtos;
using ECommerce.Service.Mapping.Manual;
using equals.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Moq;
using Npgsql;
using Xunit;

namespace ECommerce.Tests.Video;

public sealed class YouTubeVideoTests
{
    public sealed class IsolatedVideoFactAttribute : FactAttribute
    {
        public IsolatedVideoFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HVAC_VIDEO_TEST_DATABASE"))) Skip = "Requires isolated local PostgreSQL.";
        }
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=AbCdEfGhI12", "AbCdEfGhI12")]
    [InlineData("https://youtube.com/watch?feature=share&v=AbCdEfGhI12&t=15", "AbCdEfGhI12")]
    [InlineData("https://m.youtube.com/watch?v=ZyXwVuTsR_1", "ZyXwVuTsR_1")]
    [InlineData("https://youtu.be/AbCdEfGhI12?si=abc-def&feature=shared", "AbCdEfGhI12")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void AcceptsOnlyCanonicalId(string? url, string? id)
    {
        Assert.True(YouTubeVideoLink.TryNormalize(url,out var actual));
        Assert.Equal(id,actual);
        Assert.True(new YouTubeVideoUrlAttribute().IsValid(url));
    }
    [Theory]
    [InlineData("http://www.youtube.com/watch?v=AbCdEfGhI12")]
    [InlineData("//www.youtube.com/watch?v=AbCdEfGhI12")]
    [InlineData("https://youtube.com.evil.example/watch?v=AbCdEfGhI12")]
    [InlineData("https://youtube.com@evil.example/watch?v=AbCdEfGhI12")]
    [InlineData("https://user@youtube.com/watch?v=AbCdEfGhI12")]
    [InlineData("https://www.youtube.com:443/watch?v=AbCdEfGhI12")]
    [InlineData("https://youtube.com/embed/AbCdEfGhI12")]
    [InlineData("https://youtube.com/shorts/AbCdEfGhI12")]
    [InlineData("https://youtube.com/Watch?v=AbCdEfGhI12")]
    [InlineData("https://youtube.com/watch?v=short")]
    [InlineData("https://youtube.com/watch?v=AbCdEfGhI12&v=ZyXwVuTsR_1")]
    [InlineData("https://youtube.com/watch?v=AbCdEfGhI12&V=ZyXwVuTsR_1")]
    [InlineData("https://youtube.com/watch?%76=AbCdEfGhI12")]
    [InlineData("https://youtu.be/AbCdEfGhI12/")]
    [InlineData("https://youtu.be/AbCdEfGhI12?v=ZyXwVuTsR_1")]
    [InlineData("https://youtu.be/AbCdEfGhK12")]
    [InlineData("https://youtu.be/AbCdEfGhI12#script")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://youtu.be/AbCdEfGhI12?x=\"<script>")]
    public void RejectsMalformedOrForeignLinks(string url)
    {
        Assert.False(YouTubeVideoLink.TryNormalize(url,out var id)); Assert.Null(id);
        Assert.False(new YouTubeVideoUrlAttribute().IsValid(url));
    }

    [IsolatedVideoFact]
    public async Task PostgreSql_Migration_PreserveOmitted_Replace_Clear_RejectBeforeMutation()
    {
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("HVAC_VIDEO_TEST_DATABASE"));
        Assert.Equal("127.0.0.1", cs.Host); Assert.StartsWith("hvac_video_test_", cs.Database); Assert.True(cs.Port >= 20000);
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(cs.ConnectionString).Options;
        var user = new Mock<ICurrentUserService>(); user.SetupGet(x => x.UserId).Returns("qa");
        var clock = new Mock<IDateTime>(); clock.SetupGet(x => x.Now).Returns(() => DateTime.UtcNow);
        await using var db = new ApplicationDbContext(options, user.Object, clock.Object);
        Assert.Contains("20261225000300_AddProductYouTubeVideoId", db.Database.GetMigrations());
        Assert.False(db.Database.HasPendingModelChanges());
        await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Products\" DROP COLUMN \"YouTubeVideoId\"");
        var migration = new ECommerce.Repository.Migrations.AddProductYouTubeVideoId();
        foreach (var command in db.GetService<IMigrationsSqlGenerator>().Generate(migration.UpOperations, db.Model))
            await db.Database.ExecuteSqlRawAsync(command.CommandText);
        var category = new ECommerce.Domain.Entity.Category { Name = "QA", Slug = "qa", Description = "", IsActive = true, MetaTitle = "", MetaDescription = "", MetaKeywords = "", CanonicalUrl = "", OgTitle = "", OgDescription = "", OgImage = "" };
        db.Categories.Add(category); await db.SaveChangesAsync();
        var create = new CreateProductDto
        {
            Name="QA product", Slug="qa-product",SKU="qa-sku", ShortDescription="",Description="",TechnicalDetails="",DeliveryInstallationDetails="",DocumentsDetails="",
            BasePrice=100, Quantity=1, IsPublished=true, Brand="QA",BrandLogoUrl="", MetaTitle="",MetaDescription="",MetaKeywords="",CanonicalUrl="",
            OgTitle="",OgDescription="",OgImage="",GTIN="",MPN="",CategoryId=category.Id, YouTubeVideoUrl="https://youtu.be/AbCdEfGhI12?si=abc"
        };
        var product = create.ToEntity(); product.RowVersion=[1]; db.Products.Add(product); await db.SaveChangesAsync();
        var id = product.Id;
        db.ChangeTracker.Clear();
        var stored = await db.Products.SingleAsync(x=>x.Id==id);
        Assert.Equal("AbCdEfGhI12",stored.YouTubeVideoId);
        Assert.Equal("AbCdEfGhI12",stored.ToDto().YouTubeVideoId);
        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Assert.Equal("AbCdEfGhI12",JsonSerializer.SerializeToElement(stored.ToDto(),jsonOptions).GetProperty("youtubeVideoId").GetString());
        UpdateProductDto Fields(string? video, string name) => new()
        {
            Id=id,Name=name,Slug=create.Slug,SKU=create.SKU,ShortDescription="",Description="",TechnicalDetails="",DeliveryInstallationDetails="",DocumentsDetails="",
            BasePrice=100,Quantity=1,IsPublished=true,Brand="QA",BrandLogoUrl="",MetaTitle="",MetaDescription="",MetaKeywords="",CanonicalUrl="",
            OgTitle="",OgDescription="",OgImage="",TwitterCardType="summary_large_image",GTIN="",MPN="",CategoryId=category.Id,YouTubeVideoUrl=video
        };
        // Old client omits new JSON field; explicit null also preserves.
        var legacy = JsonSerializer.SerializeToElement(Fields(null,"Legacy title"),jsonOptions);
        var dict = legacy.EnumerateObject().Where(p=>p.Name!="youtubeVideoUrl").ToDictionary(p=>p.Name,p=>p.Value);
        var request = JsonSerializer.Deserialize<UpdateProductDto>(JsonSerializer.Serialize(dict),jsonOptions)!;
        request.ApplyTo(stored); await db.SaveChangesAsync();
        Assert.Equal("AbCdEfGhI12",stored.YouTubeVideoId);
        Assert.Throws<ArgumentException>(()=>Fields("https://evil.example/video","Oops").ApplyTo(stored));
        Assert.Equal("Legacy title",stored.Name);
        Assert.Equal("AbCdEfGhI12",stored.YouTubeVideoId);
        Fields("https://www.youtube.com/watch?v=ZyXwVuTsR_1","New title").ApplyTo(stored); await db.SaveChangesAsync();
        db.ChangeTracker.Clear(); stored = await db.Products.SingleAsync(x=>x.Id==id);
        Assert.Equal("ZyXwVuTsR_1",stored.ToDto().YouTubeVideoId);
        // explicit blank is clear, not the old metadata-only default
        Fields("","Cleared").ApplyTo(stored); await db.SaveChangesAsync();
        db.ChangeTracker.Clear(); stored = await db.Products.SingleAsync(x=>x.Id==id);
        Assert.Null(stored.YouTubeVideoId);
        Assert.Null(stored.ToDto().YouTubeVideoId);
    }
}
