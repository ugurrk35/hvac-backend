using System.Security.Claims;
using ECommerce.API.Controllers;
using ECommerce.Domain.Entity;
using ECommerce.Domain.Interfaces;
using ECommerce.Repository.Data;
using ECommerce.Service.Response;
using equals.Domain.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Moq;
using Npgsql;
using Xunit;

namespace ECommerce.Tests.Favorites;

public class AccountFavoritesTests
{
    public sealed class IsolatedPostgresFactAttribute : FactAttribute
    {
        public IsolatedPostgresFactAttribute() { if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HVAC_FAVORITES_TEST_DATABASE"))) Skip = "Requires isolated PostgreSQL fixture."; }
    }

    [IsolatedPostgresFact]
    public async Task AuthenticatedFavorites_ArePrivate_IdempotentAndOnlyAvailableProducts()
    {
        var config = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("HVAC_FAVORITES_TEST_DATABASE"));
        Assert.Equal("127.0.0.1", config.Host);
        Assert.StartsWith("hvac_favorites_test_", config.Database);
        Assert.True(config.Port >= 20000);
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(config.ConnectionString).Options;
        var actor = new Mock<ICurrentUserService>(); actor.SetupGet(x => x.UserId).Returns("local-qa-favorites");
        var clock = new Mock<IDateTime>(); clock.SetupGet(x => x.Now).Returns(() => DateTime.UtcNow);
        ApplicationDbContext CreateDb() => new(options, actor.Object, clock.Object);
        await using var db = CreateDb(); await db.Database.EnsureCreatedAsync();
        var category = new ECommerce.Domain.Entity.Category { Name = "Favorites", Slug = "favorite-catalog", Description = "", IsActive = true, MetaTitle = "", MetaDescription = "", MetaKeywords = "", CanonicalUrl = "", OgTitle = "", OgDescription = "", OgImage = "" };
        var a = new ApplicationUser { FirstName = "A", LastName = "Fixture", UserName = "qa-a", Email = "qa-a@example.invalid" };
        var b = new ApplicationUser { FirstName = "B", LastName = "Fixture", UserName = "qa-b", Email = "qa-b@example.invalid" };
        db.AddRange(category, a, b); await db.SaveChangesAsync();
        Product Make(string slug, int quantity, bool published, bool active = true) => new()
        {
            Name = slug, Slug = slug, SKU = slug, Brand = "", GTIN = "", MPN = "", ShortDescription = "", Description = "", TechnicalDetails = "", DeliveryInstallationDetails = "", DocumentsDetails = "", BasePrice = 100, DiscountPrice = 90, Quantity = quantity, MetaTitle = "", MetaDescription = "", MetaKeywords = "", CanonicalUrl = "", OgTitle = "", OgDescription = "", OgImage = "", IsPublished = published, IsActive = active, CategoryId = category.Id, RowVersion = [1]
        };
        var stocked = Make("stocked", 5, true); var soldOut = Make("sold-out", 0, true); var draft = Make("draft", 5, false); var inactive = Make("inactive", 5, true, false);
        db.AddRange(stocked, soldOut, draft, inactive); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        AccountController Controller(ApplicationDbContext context, int? id)
        {
            var identity = id.HasValue ? new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, id.Value.ToString()) }, "fixture") : new ClaimsIdentity();
            return new AccountController(context, null!, null!, null!) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } } };
        }
        async Task<List<FavoriteResponse>> Get(AccountController controller) => Assert.IsType<DataResponse<List<FavoriteResponse>>>(Assert.IsType<OkObjectResult>(await controller.GetFavorites()).Value).Data;
        var guest = Controller(db, null); Assert.IsType<UnauthorizedResult>(await guest.GetFavorites()); Assert.IsType<UnauthorizedResult>(await guest.AddFavorite(stocked.Id)); Assert.IsType<UnauthorizedResult>(await guest.RemoveFavorite(stocked.Id));
        var accountA = Controller(db, a.Id); var accountB = Controller(db, b.Id);
        Assert.IsType<NotFoundObjectResult>(await accountA.AddFavorite(draft.Id)); Assert.IsType<NotFoundObjectResult>(await accountA.AddFavorite(inactive.Id));
        await using (var first = CreateDb()) await using (var second = CreateDb())
        {
            var results = await Task.WhenAll(Controller(first, a.Id).AddFavorite(stocked.Id), Controller(second, a.Id).AddFavorite(stocked.Id));
            Assert.All(results, response => Assert.IsType<OkObjectResult>(response));
        }
        Assert.Equal(1, await db.CustomerFavorites.CountAsync());
        Assert.True(Assert.Single(await Get(accountA)).InStock); Assert.Empty(await Get(accountB));
        Assert.Equal("private, no-store", accountA.Response.Headers.CacheControl.ToString());
        Assert.IsType<OkObjectResult>(await accountA.AddFavorite(soldOut.Id)); Assert.False((await Get(accountA)).Single(item => item.ProductId == soldOut.Id).InStock);
        Assert.IsType<OkObjectResult>(await accountB.AddFavorite(stocked.Id)); Assert.Single(await Get(accountB));
        Assert.IsType<OkObjectResult>(await accountB.RemoveFavorite(stocked.Id)); Assert.IsType<OkObjectResult>(await accountB.RemoveFavorite(stocked.Id)); Assert.Empty(await Get(accountB)); Assert.Equal(2, (await Get(accountA)).Count);
        Assert.IsType<OkObjectResult>(await accountB.AddFavorite(stocked.Id)); Assert.Single(await Get(accountB));
        await db.Products.Where(p => p.Id == stocked.Id).ExecuteUpdateAsync(set => set.SetProperty(p => p.IsPublished, false));
        Assert.Empty(await Get(accountB)); Assert.Equal(soldOut.Id, Assert.Single(await Get(accountA)).ProductId);
    }
}
