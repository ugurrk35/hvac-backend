using System.Text.Json;
using ECommerce.API.Controllers;
using ECommerce.API.Controllers.Admin;
using ECommerce.API.Services;
using ECommerce.Domain.Dtos;
using ECommerce.Domain.Entity;
using ECommerce.Domain.Interfaces;
using ECommerce.Repository.Data;
using ECommerce.Repository.Repo;
using ECommerce.Service.Concrete;
using ECommerce.Service.Dtos.OrderDtos;
using ECommerce.Service.Response;
using equals.Domain.Interfaces;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using Xunit;

namespace ECommerce.Tests.Pricing;

public sealed class CampaignLocationPricingTests
{
    public sealed class IsolatedPostgresFactAttribute : FactAttribute
    {
        public IsolatedPostgresFactAttribute() { if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HVAC_LOCATION_TEST_DATABASE"))) Skip = "Isolated location pricing PostgreSQL fixture required."; }
    }

    [IsolatedPostgresFact]
    public async Task RealPostgres_CityDistrict_ServerQuote_SeparateCartSnapshots_AndCheckoutTotals()
    {
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("HVAC_LOCATION_TEST_DATABASE"));
        Assert.Equal("127.0.0.1", cs.Host);
        Assert.StartsWith("hvac_location_test_", cs.Database);
        Assert.True(cs.Port >= 20000);
        var user = new Mock<ICurrentUserService>();
        user.SetupGet(x => x.UserId).Returns("local-montaj-qa");
        var clock = new Mock<IDateTime>();
        clock.SetupGet(x => x.Now).Returns(() => DateTime.UtcNow);
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(cs.ConnectionString).Options;
        await using var db = new ApplicationDbContext(options, user.Object, clock.Object);
        await db.Database.EnsureCreatedAsync();
        var admin = new AdminProductCampaignPackagesController(db);
        var locationRows = new List<SaveProductCampaignLocationRequest>
        {
            new("İstanbul", null, 500m),
            new("İstanbul", "Kadıköy", 1250.50m),
            new("İstanbul", "Ümraniye", 1250.50m),
            new("Ankara", "Çankaya", 3000m)
        };
        var groups = new List<SaveProductCampaignGroupRequest>
        {
            new("pipe", "Boru", true, [new("Standard",0m,true),new("Extra",250m,false)])
        };
        var save = new SaveProductCampaignPackageRequest("Fixture only", "Local QA", 10000m, false, 1, true, locationRows, groups);
        Assert.IsType<BadRequestObjectResult>(await admin.Create(save with { Locations = [..locationRows, new(" istanbul ", "KADIKÖY", 999m)] }));
        Assert.IsType<BadRequestObjectResult>(await admin.Create(save with { Locations = [new("", null, 0m)] }));
        Assert.IsType<BadRequestObjectResult>(await admin.Create(save with { Locations = [new("İstanbul", null, 0.001m)] }));
        Assert.Equal(0, await db.ProductCampaignPackages.CountAsync());
        var packageDto = Assert.IsType<DataResponse<ProductCampaignPackageAdminDto>>(Assert.IsType<OkObjectResult>(await admin.Create(save)).Value).Data;
        var optionId = packageDto.Groups.Single().Options.Single(x => x.IsDefault).Id;
        var extraOptionId = packageDto.Groups.Single().Options.Single(x => !x.IsDefault).Id;

        var category = new ECommerce.Domain.Entity.Category { Name = "Fixture category", Slug = "fixture-category", Description = "", IsActive = true, MetaTitle = "", MetaDescription = "", MetaKeywords = "", CanonicalUrl = "", OgTitle = "", OgDescription = "", OgImage = "" };
        db.Categories.Add(category);
        await db.SaveChangesAsync();
        var product = new Product
        {
            Name = "Fixture product", Slug = "fixture-product", SKU = "fixture-sku",
            ShortDescription = "", Description = "", BasePrice = 2000m, DiscountPrice = 1800m,
            CampaignStartingPrice = 12000m, Quantity = 100, Brand = "Fixture", CategoryId = category.Id,
            MetaTitle = "", MetaDescription = "", MetaKeywords = "", CanonicalUrl = "", OgTitle = "", OgDescription = "", OgImage = "", GTIN = "", MPN = "",
            IsPublished = true, IsActive = true, RowVersion = [1], CampaignPackageIdsJson = JsonSerializer.Serialize(new[] { packageDto.Id })
        };
        var cart = new ShoppingCart { GuestIdentifier = Guid.NewGuid(), IsActive = true, TotalAmount = 0m, CartItems = new List<CartItem>() };
        var shipping = new ShippingMethod { Name = "Fixture shipping", Price = 0m, TrackingUrl = "", IsActive = true };
        db.AddRange(product, cart, shipping);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var quotes = new ProductCampaignQuoteService(db);
        ProductCampaignQuoteRequest Req(string city, string? district, int option) => new(product.Id, city, district, [option]);
        var cityPrice = await quotes.QuoteAsync(packageDto.Id, Req("İstanbul", null, optionId));
        Assert.Equal(12500m, cityPrice.Total);
        Assert.Equal(500m, cityPrice.LocationAdjustment);
        var districtPrice = await quotes.QuoteAsync(packageDto.Id, Req("İstanbul", "Kadıköy", optionId));
        Assert.Equal(13250.50m, districtPrice.Total);
        Assert.Equal(1250.50m, districtPrice.LocationAdjustment);
        Assert.Equal(13500.50m, (await quotes.QuoteAsync(packageDto.Id, Req("İstanbul", "Kadıköy", extraOptionId))).Total);
        Assert.Equal(15000m, (await quotes.QuoteAsync(packageDto.Id, Req("Ankara", "Çankaya", optionId))).Total);
        Assert.Equal(12500m, (await quotes.QuoteAsync(packageDto.Id, Req("İstanbul", "Other district", optionId))).Total); // Explicit city-wide fallback.
        await Assert.ThrowsAsync<ArgumentException>(() => quotes.QuoteAsync(packageDto.Id, Req("Ankara", null, optionId)));
        await Assert.ThrowsAsync<ArgumentException>(() => quotes.QuoteAsync(packageDto.Id, Req("Ankara", "Unknown", optionId)));
        await Assert.ThrowsAsync<ArgumentException>(() => quotes.QuoteAsync(packageDto.Id, Req("Unknown", null, optionId)));

        var repo = new ShoppingCartRepository(db, NullLogger<ShoppingCartRepository>.Instance);
        var shippingRepo = new ShippingMethodRepository(db);
        var priceService = new PriceQuoteService(repo, shippingRepo, db);
        var cartService = new ShoppingCartService(repo, Mock.Of<IUnitOfWork>(), NullLogger<ShoppingCartService>.Instance, priceService);
        var env = new Mock<IWebHostEnvironment>();
        env.SetupGet(e => e.ContentRootPath).Returns(Path.GetTempPath());
        var controller = new ShoppingCartController(cartService, NullLogger<ShoppingCartController>.Instance, quotes, env.Object);
        var bogus = new AddCampaignItemRequestDto { ProductId = product.Id, PackageId = packageDto.Id, City = "Ankara", District = "Unknown", Quantity = 1, OptionIds = [optionId] };
        Assert.IsType<BadRequestObjectResult>(await controller.AddCampaignItemToCart(cart.Id,bogus,CancellationToken.None));
        Assert.Equal(0, await db.CartItems.CountAsync());

        // Request includes bogus client total fields. DTO accepts only selections;
        // controller calculates server snapshot using actual package/location data.
        var tampered = JsonSerializer.Deserialize<AddCampaignItemRequestDto>(JsonSerializer.Serialize(new {
            productId = product.Id, packageId = packageDto.Id, city = "İstanbul", district = "Kadıköy", quantity = 1,
            optionIds = new[] {optionId}, total = 1, unitPriceSnapshot = 1, locationAdjustment = 0
        }), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var result = Assert.IsType<DataResponse<ProductCampaignQuoteResult>>(Assert.IsType<OkObjectResult>(await controller.AddCampaignItemToCart(cart.Id,tampered,CancellationToken.None)).Value).Data;
        Assert.Equal(13250.50m,result.Total);
        db.ChangeTracker.Clear();
        tampered.District = "Ümraniye"; // Same price, different installation location must not merge.
        Assert.IsType<OkObjectResult>(await controller.AddCampaignItemToCart(cart.Id,tampered,CancellationToken.None));
        db.ChangeTracker.Clear();
        var items = await db.CartItems.AsNoTracking().OrderBy(x=>x.Id).ToListAsync();
        Assert.Equal(2,items.Count);
        Assert.All(items,x=> { Assert.Equal(13250.50m,x.UnitPriceSnapshot); Assert.Equal(1,x.Quantity); });
        Assert.Equal("Kadıköy", JsonDocument.Parse(items[0].CampaignSnapshotJson!).RootElement.GetProperty("district").GetString());
        Assert.Equal("Ümraniye", JsonDocument.Parse(items[1].CampaignSnapshotJson!).RootElement.GetProperty("district").GetString());
        var cartDetails = await cartService.GetCartWithDetailsDtoAsync(cart.Id);
        Assert.Equal(26501m,cartDetails!.TotalAmount);
        Assert.All(cartDetails.CartItems,x=>Assert.NotNull(x.CampaignSnapshotJson));
        var checkout = Assert.IsType<DataResponse<CartQuoteDto>>(Assert.IsType<OkObjectResult>(await controller.GetCartQuote(cart.Id, shipping.Id, null,"İstanbul","Kadıköy")).Value).Data;
        Assert.Equal(26501m,checkout.GrandTotal);
        Assert.Equal(26501m,checkout.MerchandiseSubtotal);
        Assert.All(checkout.Items,x=>Assert.Equal(13250.50m,x.EffectiveUnitPrice));

        // Execute actual guest checkout order persistence, with no gateway,
        // network calls or payment. Client-submitted total is intentionally false.
        db.ChangeTracker.Clear();
        var payment = new PaymentMethod { Name = "Fixture unpaid method", IsActive = true };
        db.PaymentMethods.Add(payment);
        await db.SaveChangesAsync();
        var actualUnit = new ECommerce.Repository.UnitOfWork.UnitOfWork(
            context: db, productRepository: new ProductRepository(db), categoryRepository: null!,
            imageRepository: null!, productAttributeRepository: null!, productAttributeValueRepository: null!,
            productAttributeCombinationRepository: null!, productAttributeCombinationValueRepository: null!,
            productTagRepository: null!, productProductTagRepository: null!, productRelatedRepository: null!,
            paymentMethodRepository: new PaymentMethodRepository(db), orderStatusHistoryRepository: null!,
            shoppingCartRepository: repo, productImageRepository: null!, userIdentityRepository: null!,
            roleIdentityRepository: null!, productPriceRepository: null!, blogPostRepository: null!,
            blogCategoryRepository: null!, blogPostCommentRepository: null!, blogTagRepository: null!);
        var orders = new OrderService(new OrderRepository(db), actualUnit, null!, priceService);
        AddressDto Address() => new() { Country = "TR", City = "İstanbul", District = "Kadıköy", Neighborhood = "Fixture", AddressLine = "Fixture address", PostalCode = "00000" };
        var order = await orders.CreateGuestOrderFromCartAsync(new CreateOrderDto {
            ShoppingCartId = cart.Id, GuestIdentifier = cart.GuestIdentifier, TotalAmount = 1m,
            PaymentMethodId = payment.Id, ShippingMethodId = shipping.Id, ShippingAddress = Address(), BillingAddress = Address(),
            CustomerFirstName = "Fixture", CustomerLastName = "Customer", CustomerEmail = "fixture@example.invalid", CustomerPhone = "0000000000", Notes = ""
        });
        Assert.Equal(26501m,order.TotalAmount);
        Assert.Equal(PaymentStatus.Unpaid,order.PaymentStatus);
        db.ChangeTracker.Clear();
        var stored = await db.Orders.Include(x=>x.OrdersItems).SingleAsync(x=>x.Id==order.Id);
        Assert.Equal(26501m,stored.TotalAmount);
        Assert.Equal(2,stored.OrdersItems.Count);
        Assert.All(stored.OrdersItems,x=>Assert.Equal(13250.50m,x.Price));
        Assert.Equal(new [] {"Kadıköy","Ümraniye"},stored.OrdersItems.Select(x=>JsonDocument.Parse(x.CampaignSnapshotJson!).RootElement.GetProperty("district").GetString()).OrderBy(x=>x,StringComparer.Ordinal).ToArray());
    }
}
