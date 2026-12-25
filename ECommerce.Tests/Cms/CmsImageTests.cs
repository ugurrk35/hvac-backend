using AngleSharp.Html.Parser;
using ECommerce.API.Controllers.Admin;
using ECommerce.API.Controllers;
using ECommerce.API.Helper;
using ECommerce.Domain.Interfaces;
using ECommerce.Repository.Data;
using equals.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using Xunit;

namespace ECommerce.Tests.Cms;

public sealed class CmsImageTests
{
    [Theory]
    [InlineData("/uploads/images/a1.jpg")]
    [InlineData("/api/uploads/images/b2.png")]
    [InlineData("https://api.kombiklimaburada.com/uploads/images/ab-c.webp")]
    public void ApprovedMediaIsCanonical(string src)
    {
        var actual = CmsContentSanitizer.SafeImageUrl(src);
        Assert.NotNull(actual);
        Assert.StartsWith("https://api.kombiklimaburada.com/uploads/images/", actual);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:image/svg+xml;base64,PHN2Zz4=")]
    [InlineData("https://evil.invalid/uploads/images/a.png")]
    [InlineData("https://api.kombiklimaburada.com.evil.invalid/uploads/images/a.png")]
    [InlineData("https://api.kombiklimaburada.com@evil.invalid/uploads/images/a.png")]
    [InlineData("//api.kombiklimaburada.com/uploads/images/a.png")]
    [InlineData("/uploads/images/../a.png")]
    [InlineData("/uploads/images/%2e%2e/a.png")]
    [InlineData("/uploads/images/a.svg")]
    [InlineData("/uploads/images/a.png?anything")]
    [InlineData("/uploads/images/a.png#x")]
    [InlineData("/uploads/images/a.png\n")]
    public void UnapprovedOrExecutableMediaIsRejected(string src)
    {
        // Surrounding whitespace is normalized by HTML parsing. Explicit newline
        // after a valid source is canonicalized but a newline within the path is denied.
        if (src.EndsWith("\n")) src = src.Replace(".png\n", ".p\nng");
        Assert.Null(CmsContentSanitizer.SafeImageUrl(src));
        Assert.Empty(new HtmlParser().ParseDocument(CmsContentSanitizer.Sanitize($"<img src='{src}'>")).QuerySelectorAll("img"));
    }

    [Fact]
    public void TwoImagesAndSafeAttributesSurviveRepeatedSanitization()
    {
        const string html = "<p>before</p><img src='/uploads/images/a.jpg' alt='first' width='320' height='240' onerror='alert(1)' style='display:none' srcset='https://evil.invalid/x.png 2x'><p>between</p><img src='/api/uploads/images/b.webp' alt='second' width='999999' height='240'><script>alert(1)</script><a href='javascript:alert(1)'>x</a><svg onload='alert(1)'></svg>";
        var cleaned = CmsContentSanitizer.Sanitize(html);
        var doc = new HtmlParser().ParseDocument(cleaned);
        var images = doc.QuerySelectorAll("img");
        Assert.Equal(2, images.Length);
        Assert.Equal("first", images[0].GetAttribute("alt"));
        Assert.Equal("320", images[0].GetAttribute("width"));
        Assert.Equal("240", images[0].GetAttribute("height"));
        Assert.Null(images[1].GetAttribute("width"));
        Assert.Null(images[0].GetAttribute("onerror"));
        Assert.Null(images[0].GetAttribute("srcset"));
        Assert.Null(images[0].GetAttribute("style"));
        Assert.Empty(doc.QuerySelectorAll("script,svg"));
        Assert.False(cleaned.Contains("javascript:", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(cleaned, CmsContentSanitizer.Sanitize(cleaned));
    }

    public sealed class CmsPgFactAttribute : FactAttribute
    {
        public CmsPgFactAttribute() { if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HVAC_CMS_TEST_DATABASE"))) Skip = "Run isolated PG fixture."; }
    }

    [CmsPgFact]
    public async Task TwoImagesSurviveCreateEditAndPublicFetchInIsolatedPostgres()
    {
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("HVAC_CMS_TEST_DATABASE"));
        Assert.Equal("127.0.0.1", cs.Host);
        Assert.StartsWith("hvac_cms_test_", cs.Database);
        Assert.True(cs.Port >= 20000);
        var opts = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(cs.ConnectionString).Options;
        var user = new Mock<ICurrentUserService>(); user.SetupGet(x => x.UserId).Returns("cms-local-qa");
        var clock = new Mock<IDateTime>(); clock.SetupGet(x => x.Now).Returns(() => DateTime.UtcNow);
        await using var db = new ApplicationDbContext(opts, user.Object, clock.Object);
        await db.Database.EnsureCreatedAsync();
        var controller = new AdminPagesController(db, user.Object);
        var dto = new AdminPagesController.UpsertPageDto
        {
            Title = "CMS sample", Slug = "cms-local-test", IsPublished = true,
            ContentHtml = "<p>initial</p><img src='/uploads/images/a.png' alt='one'><img src='/uploads/images/b.webp' alt='two' width='300'>"
        };
        Assert.IsType<OkObjectResult>(await controller.Create(dto));
        db.ChangeTracker.Clear();
        var created = await db.CmsPages.SingleAsync();
        var first = created.ContentHtml;
        Assert.Equal(2, new HtmlParser().ParseDocument(first).QuerySelectorAll("img").Length);
        var id = created.Id;
        Assert.IsType<OkObjectResult>(await controller.GetById(id));
        dto.Title = "CMS sample updated";
        dto.ContentHtml = first.Replace("initial", "updated");
        Assert.IsType<OkObjectResult>(await controller.Update(id, dto));
        db.ChangeTracker.Clear();
        var stored = await db.CmsPages.SingleAsync();
        Assert.Contains("updated", stored.ContentHtml);
        Assert.Equal(2, new HtmlParser().ParseDocument(stored.ContentHtml).QuerySelectorAll("img").Length);
        var linkedImage = new ECommerce.Domain.Entity.Image { Url = "/uploads/images/a.png", Title = "linked", FileExtension = ".png", IsActive = true, Width = 1, Height = 1, SizeInBytes = 1, UploadedAt = DateTime.UtcNow };
        var unlinkedImage = new ECommerce.Domain.Entity.Image { Url = "/uploads/images/other.png", Title = "unused", FileExtension = ".png", IsActive = true, Width = 1, Height = 1, SizeInBytes = 1, UploadedAt = DateTime.UtcNow };
        db.Images.AddRange(linkedImage, unlinkedImage);
        await db.SaveChangesAsync();
        var images = new ECommerce.Repository.Repo.ImageRepository(db);
        Assert.True(await images.IsImageInUseAsync(linkedImage.Id));
        Assert.False(await images.IsImageInUseAsync(unlinkedImage.Id));
        Assert.Equal(unlinkedImage.Id, Assert.Single(await images.GetUnusedImagesAsync()).Id);
        var storefront = new PagesController(db, NullLogger<PagesController>.Instance);
        var output = Assert.IsType<OkObjectResult>(await storefront.GetBySlug(dto.Slug));
        var publicPage = Assert.IsType<ECommerce.Service.Response.DataResponse<PagesController.PublicPageDto>>(output.Value);
        Assert.Equal(stored.ContentHtml, publicPage.Data.ContentHtml);

        // Same database and controller instances prove no stale public projection after edits.
        dto.IsPublished = false;
        Assert.IsType<OkObjectResult>(await controller.Update(id, dto));
        Assert.IsType<NotFoundObjectResult>(await storefront.GetBySlug(dto.Slug));
        Assert.IsType<OkObjectResult>(await controller.GetById(id));
        dto.IsPublished = true;
        Assert.IsType<OkObjectResult>(await controller.Update(id, dto));
        Assert.IsType<OkObjectResult>(await storefront.GetBySlug(dto.Slug));
        Assert.IsType<OkObjectResult>(await controller.Delete(id));
        Assert.IsType<NotFoundObjectResult>(await storefront.GetBySlug(dto.Slug));
        var cache = typeof(PagesController).GetMethod(nameof(PagesController.GetBySlug))!
            .GetCustomAttributes(typeof(ResponseCacheAttribute), false).Cast<ResponseCacheAttribute>().Single();
        Assert.True(cache.NoStore);
        Assert.Equal(ResponseCacheLocation.None, cache.Location);
    }
}
