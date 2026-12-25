using ECommerce.API.Controllers;
using ECommerce.API.Controllers.Admin;
using ECommerce.Domain.Entity;
using ECommerce.Domain.Interfaces;
using ECommerce.Repository.Data;
using ECommerce.Repository.Repo;
using ECommerce.Service.Concrete;
using ECommerce.Service.Dtos.ProductDtos;
using ECommerce.Service.Dtos.ProductAttributeDtos;
using ECommerce.Service.Response;
using equals.Domain.Interfaces;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using Xunit;

namespace ECommerce.Tests.ProductAttribute;

public sealed class CapacityFilterTests
{
    public sealed class LocalPostgresFactAttribute : FactAttribute
    {
        public LocalPostgresFactAttribute() { if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HVAC_CAPACITY_TEST_DATABASE"))) Skip = "Requires separate isolated PostgreSQL fixture."; }
    }

    [LocalPostgresFact]
    public async Task ActualCapacityOptions_CombinedFilters_AndStablePagination()
    {
        var cfg = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("HVAC_CAPACITY_TEST_DATABASE"));
        Assert.Equal("127.0.0.1", cfg.Host); Assert.StartsWith("hvac_capacity_test_", cfg.Database); Assert.True(cfg.Port >= 20000);
        var actor = new Mock<ICurrentUserService>(); actor.SetupGet(x => x.UserId).Returns("local-capacity-qa");
        var clock = new Mock<IDateTime>(); clock.SetupGet(x => x.Now).Returns(() => DateTime.UtcNow);
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(cfg.ConnectionString).Options, actor.Object, clock.Object);
        await db.Database.EnsureCreatedAsync();
        ECommerce.Domain.Entity.Category Category(string name) => new() { Name = name, Slug = name, Description = "", IsActive = true, MetaTitle = "", MetaDescription = "", MetaKeywords = "", CanonicalUrl = "", OgTitle = "", OgDescription = "", OgImage = "" };
        var climate = Category("climate"); var boilers = Category("boilers"); db.AddRange(climate, boilers); await db.SaveChangesAsync();
        ECommerce.Domain.Entity.ProductAttribute Attribute(string name) => new() { Name = name, IsActive = true, TextPrompt = "" };
        var btu = Attribute("Soğutma Kapasitesi (BTU/h)"); var kw = Attribute("Isıtma Kapasitesi (kW)"); var other = Attribute("Not"); other.IsPersonalizationText = true;
        db.AddRange(btu, kw, other); await db.SaveChangesAsync();
        ProductAttributeValue Value(ECommerce.Domain.Entity.ProductAttribute attr, string value, bool active = true) => new() { ProductAttributeId = attr.Id, Value = value, IsActive = active };
        var b9 = Value(btu, "9000 BTU/h"); var b12 = Value(btu, "12000 BTU/h"); var b18 = Value(btu, "18000 BTU/h", false); var b24 = Value(btu, "24000 BTU/h"); var k2 = Value(kw, "2 kW"); var k3 = Value(kw, "3 kW"); var note = Value(other, "personal");
        db.AddRange(b9, b12, b18, b24, k2, k3, note); await db.SaveChangesAsync();
        Product P(string slug, int categoryId, int quantity=2, decimal price=100, string brand="A", bool published=true, bool active=true, bool secondary=false) => new()
        {
            Name = "Same name", Slug = slug, SKU = slug, Brand = brand, GTIN = "", MPN = "", ShortDescription = "", Description = "", TechnicalDetails = "", DeliveryInstallationDetails = "", DocumentsDetails = "", BasePrice = price, Quantity = quantity, MetaTitle = "", MetaDescription = "", MetaKeywords = "", CanonicalUrl = "", OgTitle = "", OgDescription = "", OgImage = "", IsPublished = published, IsActive = active, CategoryId = categoryId, AdditionalCategoryIdsJson = secondary ? $"[{climate.Id}]" : "[]", RowVersion = [1]
        };
        var a = P("a", climate.Id); var b = P("b", boilers.Id, secondary:true); var c = P("split", climate.Id); var noStock = P("no-stock", climate.Id, quantity:0); var expensive = P("expensive", climate.Id, price:400); var wrongBrand = P("wrong-brand", climate.Id, brand:"B"); var draft = P("draft", climate.Id, published:false); var inactive = P("inactive", climate.Id, active:false); var outside = P("outside", boilers.Id); var stale = P("stale", climate.Id); var malformed = P("malformed", climate.Id);
        db.AddRange(a,b,c,noStock,expensive,wrongBrand,draft,inactive,outside,stale,malformed); await db.SaveChangesAsync();
        async Task Combo(Product p, string suffix, bool active, params (ECommerce.Domain.Entity.ProductAttribute Attr, ProductAttributeValue Val)[] values)
        {
            var combo = new ProductAttributeCombination { ProductId = p.Id, Sku = p.SKU+suffix, Quantity = 1, Price = p.BasePrice, IsActive = active }; db.Add(combo); await db.SaveChangesAsync();
            db.AddRange(values.Select(v => new ProductAttributeCombinationValue { ProductAttributeCombinationId = combo.Id, ProductAttributeId = v.Attr.Id, ProductAttributeValueId = v.Val.Id, IsActive = true })); await db.SaveChangesAsync();
        }
        await Combo(a,"x",true,(btu,b9),(kw,k2)); await Combo(b,"x",true,(btu,b12),(kw,k2)); await Combo(c,"1",true,(btu,b9),(kw,k3)); await Combo(c,"2",true,(btu,b12),(kw,k2));
        foreach(var p in new[]{noStock,expensive,wrongBrand}) await Combo(p,"x",true,(btu,b9),(kw,k2));
        await Combo(draft,"x",true,(btu,b24)); await Combo(inactive,"x",true,(btu,b24)); await Combo(outside,"x",true,(btu,b24)); await Combo(stale,"x",false,(btu,b24)); await Combo(malformed,"x",true,(kw,b24),(btu,b18),(other,note));
        db.ChangeTracker.Clear();
        var svc = new ProductService(new ProductRepository(db), Mock.Of<IUnitOfWork>(), db);
        var controller = new ProductController(svc, NullLogger<ProductController>.Instance, db, null!);
        var options = Assert.IsType<DataResponse<ProductController.ProductFilterOptionsResponse>>(Assert.IsType<OkObjectResult>((await controller.GetFilterOptions(climate.Id)).Result).Value).Data;
        Assert.Equal(new[]{b9.Id,b12.Id}.Order(),options.Attributes.Single(g=>g.Id==btu.Id).Values.Select(v=>v.Id).Order());
        Assert.Equal(new[]{k2.Id,k3.Id}.Order(),options.Attributes.Single(g=>g.Id==kw.Id).Values.Select(v=>v.Id).Order()); Assert.DoesNotContain(options.Attributes,g=>g.Id==other.Id);
        ProductFilterDto Filter(params int[] ids) => new() {CategoryId=climate.Id, Brand="A", MinPrice=80, MaxPrice=120, InStock=true, StorefrontOnly=true, AttributeValueIds=ids.ToList(), PageSize=1};
        var request = Filter(b9.Id,k2.Id); var first = await svc.GetPagedProductsAsync(request); Assert.Equal(a.Id, Assert.Single(first.Products).Id); Assert.Equal(1,first.TotalCount);
        request=Filter(b9.Id,b12.Id,k2.Id); first=await svc.GetPagedProductsAsync(request); Assert.Equal(3,first.TotalCount); request.PageNumber=2; var second=await svc.GetPagedProductsAsync(request); request.PageNumber=3; var third=await svc.GetPagedProductsAsync(request); Assert.Equal(new[]{a.Id,b.Id,c.Id},new[]{Assert.Single(first.Products).Id,Assert.Single(second.Products).Id,Assert.Single(third.Products).Id});
        request.PageNumber=int.MaxValue; Assert.Empty((await svc.GetPagedProductsAsync(request)).Products);
        foreach(var id in new[]{b18.Id,b24.Id,note.Id,int.MaxValue}) Assert.Empty((await svc.GetPagedProductsAsync(Filter(id))).Products);
        Assert.IsType<BadRequestObjectResult>((await controller.GetProducts(Filter(-1))).Result);

        var lookup = new LookupRepository(db);
        Assert.DoesNotContain(await lookup.GetProductAttributeValuesByAttributeIdAsync(btu.Id),value=>value.Id==b18.Id);
        var admin = new AdminProductController(svc, NullLogger<AdminProductController>.Instance, db, null!, null!);
        var invalid = new CreateProductDto { CategoryId=climate.Id, Slug="invalid", AttributeCombinations=[new CreateProductAttributeCombinationDto { AttributeValues=[new CreateProductAttributeCombinationValueDto { ProductAttributeId=kw.Id, ProductAttributeValueId=b12.Id }] }] };
        Assert.IsType<BadRequestObjectResult>((await admin.CreateProduct(invalid)).Result);
        Assert.Equal(11,await db.Products.CountAsync());

        var uow = new Mock<IUnitOfWork>(); uow.Setup(x=>x.CommitAsync()).Returns(async ()=> { await db.SaveChangesAsync(); }); uow.Setup(x=>x.CompleteAsync()).Returns(()=>db.SaveChangesAsync());
        var attrAdmin = new AdminProductAttributeController(new ProductAttributeService(new ProductAttributeRepository(db),uow.Object)) { ControllerContext=new ControllerContext { HttpContext=new DefaultHttpContext() } };
        db.ChangeTracker.Clear();
        var update = new ProductAttributeUpdateDto { Id=btu.Id, Name=btu.Name, TextPrompt="", ProductAttributeValues=[new ProductAttributeValueUpdateDto{Id=b9.Id,Value="9000 BTU/h"},new ProductAttributeValueUpdateDto{Value="15000 BTU/h"}] };
        Assert.IsType<OkObjectResult>((await attrAdmin.Update(btu.Id,update)).Result);
        db.ChangeTracker.Clear();
        Assert.True((await db.ProductAttributeValues.FindAsync(b9.Id))!.IsActive); Assert.True((await db.ProductAttributeValues.FindAsync(b12.Id))!.IsDeleted);
        var created = await db.ProductAttributeValues.SingleAsync(value=>value.Value=="15000 BTU/h"); Assert.True(created.IsActive); Assert.Equal(btu.Id,created.ProductAttributeId);
        Assert.Contains(await db.ProductAttributeCombinationValues.AsNoTracking().ToListAsync(),value=>value.ProductAttributeValueId==b12.Id);
        Assert.DoesNotContain(await lookup.GetProductAttributeValuesByAttributeIdAsync(btu.Id),value=>value.Id==b12.Id);
        Assert.Empty((await svc.GetPagedProductsAsync(Filter(b12.Id))).Products);
    }
}
