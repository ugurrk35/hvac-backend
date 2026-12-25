using System.Text;
using ECommerce.API.Controllers;
using ECommerce.API.Controllers.Admin;
using ECommerce.API.Helper;
using ECommerce.Domain.Interfaces;
using ECommerce.Repository.Data;
using ECommerce.Service.Response;
using equals.Domain.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Moq;
using Npgsql;
using SkiaSharp;
using Xunit;

namespace ECommerce.Tests.Branding;

public sealed class SiteBrandingTests
{
    public sealed class IsolatedBrandingFactAttribute : FactAttribute
    {
        public IsolatedBrandingFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HVAC_BRANDING_TEST_DATABASE")))
                Skip = "Requires isolated local PostgreSQL.";
        }
    }

    private static byte[] Image(SKEncodedImageFormat format, int w = 600, int h = 180)
    {
        using var bitmap = new SKBitmap(w, h);
        bitmap.Erase(SKColors.CornflowerBlue);
        using var img = SKImage.FromBitmap(bitmap);
        using var data = img.Encode(format, 90);
        return data.ToArray();
    }
    private static FormFile Upload(byte[] bytes, string mime = "image/png") =>
        new(new MemoryStream(bytes), 0, bytes.Length, "file", "../../untrusted.png") { Headers = new HeaderDictionary(), ContentType = mime };

    [Theory]
    [InlineData(SKEncodedImageFormat.Png, "image/png")]
    [InlineData(SKEncodedImageFormat.Jpeg, "image/jpeg")]
    [InlineData(SKEncodedImageFormat.Webp, "image/webp")]
    public async Task DecodesAndReencodesOnlyRaster(SKEncodedImageFormat format, string mime)
    {
        var normalized = await SiteLogoFile.NormalizeAsync(Upload(Image(format, 1600, 480), mime), default);
        Assert.NotNull(normalized);
        using var codec = SKCodec.Create(new MemoryStream(normalized!));
        Assert.Equal(SKEncodedImageFormat.Png, codec!.EncodedFormat);
        Assert.Equal(1200, codec.Info.Width); Assert.Equal(360, codec.Info.Height);
    }

    [Fact]
    public async Task RejectsInvalidAndMismatchedUpload()
    {
        Assert.Null(await SiteLogoFile.NormalizeAsync(Upload(Encoding.UTF8.GetBytes("<svg onload='alert(1)'/>"), "image/svg+xml"), default));
        Assert.Null(await SiteLogoFile.NormalizeAsync(Upload(Encoding.UTF8.GetBytes("<html>bad</html>")), default));
        Assert.Null(await SiteLogoFile.NormalizeAsync(Upload(Image(SKEncodedImageFormat.Jpeg)), default));
        Assert.Null(await SiteLogoFile.NormalizeAsync(Upload(Image(SKEncodedImageFormat.Png, 2049, 1)), default));
        Assert.Null(await SiteLogoFile.NormalizeAsync(Upload(new byte[SiteLogoFile.MaximumBytes + 1]), default));
        Assert.Null(await SiteLogoFile.NormalizeAsync(Upload(Image(SKEncodedImageFormat.Png)[..30]), default));
        Assert.Equal("Admin", typeof(AdminSiteBrandingController).GetCustomAttributes(typeof(AuthorizeAttribute), false).Cast<AuthorizeAttribute>().Single().Roles);
        Assert.Single(typeof(SiteBrandingController).GetCustomAttributes(typeof(AllowAnonymousAttribute), false));
    }

    private static SiteBrandingDto Result(IActionResult result) =>
        Assert.IsType<DataResponse<SiteBrandingDto>>(Assert.IsType<OkObjectResult>(result).Value).Data!;

    [IsolatedBrandingFact]
    public async Task PostgresMigrationUploadReplaceAndReset()
    {
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("HVAC_BRANDING_TEST_DATABASE"));
        Assert.Equal("127.0.0.1", cs.Host);
        Assert.StartsWith("hvac_brand_test_", cs.Database);
        Assert.True(cs.Port >= 20000);
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(cs.ConnectionString).Options;
        var user = new Mock<ICurrentUserService>(); user.SetupGet(x => x.UserId).Returns("qa");
        var clock = new Mock<IDateTime>(); clock.SetupGet(x => x.Now).Returns(() => DateTime.UtcNow);
        await using var db = new ApplicationDbContext(options, user.Object, clock.Object);
        Assert.Contains("20261225000400_AddSiteBranding", db.Database.GetMigrations());
        Assert.False(db.Database.HasPendingModelChanges());
        await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync("DROP TABLE \"SiteBrandings\"");
        var migration = new ECommerce.Repository.Migrations.AddSiteBranding();
        foreach (var sql in db.GetService<IMigrationsSqlGenerator>().Generate(migration.UpOperations, db.Model))
            await db.Database.ExecuteSqlRawAsync(sql.CommandText);
        var manager = new AdminSiteBrandingController(db);
        var storefront = new SiteBrandingController(db) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        Assert.False(Result(await manager.Get(default)).HasLogo);
        Assert.False(Result(await storefront.Get(default)).HasLogo);
        var first = Result(await manager.Upload(Upload(Image(SKEncodedImageFormat.Png)), null, default));
        Assert.True(first.HasLogo); Assert.NotNull(first.Version);
        Assert.Equal(first, Result(await storefront.Get(default)));
        var picture = Assert.IsType<FileContentResult>(await storefront.Logo(first.Version!.Value, default));
        Assert.Equal("image/png", picture.ContentType);
        Assert.Equal("nosniff", storefront.Response.Headers["X-Content-Type-Options"]);
        Assert.IsType<BadRequestObjectResult>(await manager.Upload(Upload([1,2,3]), first.Version, default));
        Assert.Equal(first, Result(await storefront.Get(default)));
        Assert.IsType<ConflictObjectResult>(await manager.Upload(Upload(Image(SKEncodedImageFormat.Png)), null, default));
        var second = Result(await manager.Upload(Upload(Image(SKEncodedImageFormat.Jpeg), "image/jpeg"), first.Version, default));
        Assert.NotEqual(first.Version, second.Version);
        Assert.IsType<NotFoundResult>(await storefront.Logo(first.Version.Value, default));
        Assert.IsType<ConflictObjectResult>(await manager.Reset(first.Version.Value, default));
        await using var fresh = new ApplicationDbContext(options, user.Object, clock.Object);
        Assert.Equal(second, Result(await new AdminSiteBrandingController(fresh).Get(default)));
        Assert.False(Result(await manager.Reset(second.Version!.Value, default)).HasLogo);
        Assert.False(Result(await storefront.Get(default)).HasLogo);
        Assert.IsType<NotFoundResult>(await storefront.Logo(second.Version.Value, default));
    }
}
