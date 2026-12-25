using ECommerce.Domain.Entity;
using ECommerce.Domain.Interfaces;
using ECommerce.Repository.Data;
using ECommerce.Repository.Repo;
using ECommerce.Repository.Repo.Blog;
using ECommerce.Service.Concrete;
using ECommerce.Service.Dtos.BlogDtos;
using equals.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;
using Moq;
using Npgsql;
using Xunit;

namespace ECommerce.Tests.Blog;

public sealed class BlogCoverPreservationTests
{
    public sealed class IsolatedBlogPostgresFactAttribute : FactAttribute
    {
        public IsolatedBlogPostgresFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HVAC_BLOG_TEST_DATABASE")))
                Skip = "Requires isolated local PostgreSQL.";
        }
    }

    [IsolatedBlogPostgresFact]
    public async Task MetadataLegacyArrays_ReorderReplaceAndRemove_PersistAndProject()
    {
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("HVAC_BLOG_TEST_DATABASE"));
        Assert.Equal("127.0.0.1", cs.Host);
        Assert.StartsWith("hvac_blog_test_", cs.Database);
        Assert.True(cs.Port >= 20000);
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(cs.ConnectionString).Options;
        var user = new Mock<ICurrentUserService>();
        user.SetupGet(x => x.UserId).Returns("qa");
        var clock = new Mock<IDateTime>();
        clock.SetupGet(x => x.Now).Returns(() => DateTime.UtcNow);
        await using var db = new ApplicationDbContext(options, user.Object, clock.Object);
        await db.Database.EnsureCreatedAsync();
        var category = new BlogCategory { Name = "QA", Slug = "qa", Description = "", MetaTitle = "", MetaDescription = "", MetaKeywords = "", OgTitle = "", OgDescription = "", OgImageUrl = "", CanonicalUrl = "", IsActive = true };
        var tag = new BlogTag { Name = "Tag", Slug = "tag", IsActive = true };
        var images = Enumerable.Range(1, 3).Select(i => new Image { Title = $"Image {i}", Url = $"/uploads/qa-{i}.webp", FileExtension = ".webp", UploadedAt = DateTime.UtcNow, IsActive = true }).ToArray();
        db.AddRange(category, tag);
        db.Images.AddRange(images);
        await db.SaveChangesAsync();
        var repo = new BlogPostRepository(db);
        var uow = new Mock<IUnitOfWork>();
        uow.SetupGet(x => x.BlogPostRepository).Returns(repo);
        uow.SetupGet(x => x.ImageRepository).Returns(new ImageRepository(db));
        uow.SetupGet(x => x.BlogTagRepository).Returns(new BlogTagRepository(db));
        uow.Setup(x => x.CompleteAsync()).Returns(() => db.SaveChangesAsync());
        var service = new BlogPostService(repo, uow.Object);
        BlogPostCreateDto Fields() => new()
        {
            Title = "QA post", Slug = "qa-post", Excerpt = "", Content = "<p>Test</p>", BlogCategoryId = category.Id,
            PublishDate = DateTime.UtcNow, IsPublished = true, MetaTitle = "Title", MetaDescription = "", MetaKeywords = "", OgTitle = "", OgDescription = "", OgImageUrl = "", CanonicalUrl = "", SchemaJson = "{}"
        };
        var create = Fields();
        create.TagIds = [tag.Id];
        create.ImageIds = [images[0].Id, images[1].Id];
        var post = await service.CreatePostAsync(create);
        var id = post.Id;
        db.ChangeTracker.Clear();

        var metadata = Fields(); metadata.Title = "New title"; metadata.MetaTitle = "New meta";
        await service.UpdatePostAsync(id, metadata);
        db.ChangeTracker.Clear();
        var detail = await service.GetPostForEditAsync(id);
        Assert.Equal(new[] { images[0].Id, images[1].Id }, detail.Images.Select(x => x.ImageId));
        Assert.Equal(tag.Id, Assert.Single(detail.Tags).Id);

        metadata.ImageIds = []; metadata.TagIds = []; // legacy editor payload
        await service.UpdatePostAsync(id, metadata);
        db.ChangeTracker.Clear();
        detail = await service.GetPostForEditAsync(id);
        Assert.Equal(2, detail.Images.Count);
        Assert.Single(detail.Tags);
        Assert.Equal("New meta", detail.MetaTitle);

        var invalid = Fields(); invalid.ReplaceImages = true;
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdatePostAsync(id, invalid));
        db.ChangeTracker.Clear();
        invalid.ImageIds = [999999];
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdatePostAsync(id, invalid));
        db.ChangeTracker.Clear();
        Assert.Equal(2, (await service.GetPostForEditAsync(id)).Images.Count);

        var reorder = Fields(); reorder.ReplaceImages = true; reorder.ImageIds = [images[1].Id, images[0].Id];
        await service.UpdatePostAsync(id, reorder);
        db.ChangeTracker.Clear();
        detail = await service.GetPostForEditAsync(id);
        Assert.Equal(new[] { images[1].Id, images[0].Id }, detail.Images.Select(x => x.ImageId));
        Assert.Equal(images[1].Url, Assert.Single((await service.GetPagedPostsAsync(1, 10)).Items).ImageUrl);

        reorder.ImageIds = [images[2].Id, images[0].Id];
        await service.UpdatePostAsync(id, reorder);
        db.ChangeTracker.Clear();
        detail = await service.GetPostForEditAsync(id);
        Assert.Equal(new[] { images[2].Id, images[0].Id }, detail.Images.Select(x => x.ImageId));
        Assert.Equal(images[2].Url, Assert.Single((await service.GetPagedPostsAsync(1, 10)).Items).ImageUrl);
        Assert.Single(detail.Tags);

        reorder.ImageIds = []; reorder.ReplaceTags = true; reorder.TagIds = [];
        await service.UpdatePostAsync(id, reorder);
        db.ChangeTracker.Clear();
        detail = await service.GetPostForEditAsync(id);
        Assert.Empty(detail.Images); Assert.Empty(detail.Tags);
        Assert.Equal(3, await db.Images.CountAsync());
        Assert.Equal(0, await db.BlogPostImages.CountAsync());
        Assert.Equal(0, await db.BlogPostTags.CountAsync());
    }

    [IsolatedBlogPostgresFact]
    public async Task LinkedProductsAndSeo_OnlyPublished_SortProjectionAndFreshEdits()
    {
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("HVAC_BLOG_TEST_DATABASE"));
        Assert.Equal("127.0.0.1", cs.Host);
        Assert.StartsWith("hvac_blog_test_", cs.Database);
        Assert.True(cs.Port >= 20000);
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(cs.ConnectionString).Options;
        var user = new Mock<ICurrentUserService>();
        user.SetupGet(x => x.UserId).Returns("qa");
        var clock = new Mock<IDateTime>();
        clock.SetupGet(x => x.Now).Returns(() => DateTime.UtcNow);
        await using var db = new ApplicationDbContext(options, user.Object, clock.Object);
        await db.Database.EnsureCreatedAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var blogCategory = new BlogCategory { Name = "Linked QA", Slug = "linked-qa", Description = "", MetaTitle = "", MetaDescription = "", MetaKeywords = "", OgTitle = "", OgDescription = "", OgImageUrl = "", CanonicalUrl = "", IsActive = true };
        var category = new ECommerce.Domain.Entity.Category { Name = "Linked category", Slug = "linked-category", Description = "", IsActive = true, MetaTitle = "", MetaDescription = "", MetaKeywords = "", CanonicalUrl = "", OgTitle = "", OgDescription = "", OgImage = "" };
        db.AddRange(blogCategory, category);
        await db.SaveChangesAsync();
        Product Create(int i, bool published, bool deleted = false) => new()
        {
            Name = $"Linked product {i}", Slug = $"linked-product-{i}", SKU = $"linked-sku-{i}", ShortDescription = "<p>Summary</p>",
            Description = "", BasePrice = 1000, DiscountPrice = 900, Quantity = i, Brand = "Fixture", BrandLogoUrl = "/uploads/brand.webp",
            CardHighlightsJson = "[\"Compact\"]", MetaTitle = "", MetaDescription = "", MetaKeywords = "", CanonicalUrl = "", OgTitle = "", OgDescription = "", OgImage = "", GTIN = "", MPN = "",
            IsPublished = published, IsDeleted = deleted, IsActive = true, CategoryId = category.Id, RowVersion = [1]
        };
        var first = Create(1,true); var second = Create(2,true); var unpublished = Create(3,false); var deleted = Create(4,true,true);
        db.AddRange(first, second, unpublished, deleted);
        var image = new Image { Title = "Product image", Url = "/uploads/linked.webp", FileExtension = ".webp", UploadedAt = DateTime.UtcNow };
        db.Add(image);
        await db.SaveChangesAsync();
        db.Add(new ProductImage { ProductId = second.Id, ImageId = image.Id, SortOrder = 0, IsActive = true });
        var repo = new BlogPostRepository(db);
        var uow = new Mock<IUnitOfWork>();
        uow.SetupGet(x => x.BlogPostRepository).Returns(repo);
        uow.SetupGet(x => x.ImageRepository).Returns(new ImageRepository(db));
        uow.SetupGet(x => x.BlogTagRepository).Returns(new BlogTagRepository(db));
        uow.Setup(x => x.CompleteAsync()).Returns(() => db.SaveChangesAsync());
        var service = new BlogPostService(repo, uow.Object);
        BlogPostCreateDto Fields(string slug, bool published, string title) => new()
        {
            Title = title, Slug = slug, Excerpt = "Excerpt", Content = "<p><a href=\"/urunler\">Catalog</a></p>",
            BlogCategoryId = blogCategory.Id, PublishDate = DateTime.UtcNow, IsPublished = published, MetaTitle = title + " SEO", MetaDescription = title + " metadata",
            MetaKeywords = "", OgTitle = title + " social", OgDescription = title + " share", OgImageUrl = "/uploads/linked.webp", CanonicalUrl = $"/blog/{slug}", SchemaJson = "{}"
        };
        var post = await service.CreatePostAsync(Fields("qa-linked", true, "First"));
        var empty = await service.CreatePostAsync(Fields("qa-empty", true, "Second"));
        var draft = await service.CreatePostAsync(Fields("qa-draft", false, "Draft"));
        db.AddRange(new BlogPostProduct { BlogPostId = post.Id, ProductId = first.Id, SortOrder = 2 },
            new BlogPostProduct { BlogPostId = post.Id, ProductId = second.Id, SortOrder = 1 },
            new BlogPostProduct { BlogPostId = post.Id, ProductId = unpublished.Id, SortOrder = 0 },
            new BlogPostProduct { BlogPostId = post.Id, ProductId = deleted.Id, SortOrder = 0 },
            new BlogPostProduct { BlogPostId = draft.Id, ProductId = first.Id, SortOrder = 0 });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var controller = new ECommerce.API.Controllers.BlogController(service,
            new Mock<ECommerce.Service.Abstract.IBlogCategoryService>().Object,
            new Mock<ECommerce.Service.Abstract.IBlogTagService>().Object,
            new Mock<ECommerce.Service.Abstract.IBlogPostCommentService>().Object, db);
        static System.Text.Json.JsonElement Data(Microsoft.AspNetCore.Mvc.IActionResult result)
        {
            var ok = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(result);
            return System.Text.Json.JsonSerializer.SerializeToElement(ok.Value, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)).GetProperty("data");
        }
        var products = Data(await controller.GetLinkedProducts(post.Slug));
        Assert.Equal(new[] { second.Id, first.Id }, products.EnumerateArray().Select(p => p.GetProperty("id").GetInt32()));
        Assert.Equal(1000, products[0].GetProperty("basePrice").GetDecimal());
        Assert.Equal(900, products[0].GetProperty("discountPrice").GetDecimal());
        Assert.Equal(image.Url, products[0].GetProperty("mainImageUrl").GetString());
        Assert.True(products[0].GetProperty("inStock").GetBoolean());
        Assert.Equal(0, Data(await controller.GetLinkedProducts(empty.Slug)).GetArrayLength());
        Assert.Equal(0, Data(await controller.GetLinkedProducts(draft.Slug)).GetArrayLength());
        Assert.IsType<Microsoft.AspNetCore.Mvc.NotFoundObjectResult>(await controller.GetPostBySlug(draft.Slug));
        var a = Data(await controller.GetPostBySlug(post.Slug));
        var b = Data(await controller.GetPostBySlug(empty.Slug));
        Assert.Equal("First SEO", a.GetProperty("metaTitle").GetString());
        Assert.Equal("Second metadata", b.GetProperty("metaDescription").GetString());
        await service.UpdatePostAsync(post.Id, Fields(post.Slug, true, "Updated"));
        db.ChangeTracker.Clear();
        Assert.Equal("Updated SEO", Data(await controller.GetPostBySlug(post.Slug)).GetProperty("metaTitle").GetString());
    }
}