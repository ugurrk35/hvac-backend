using ECommerce.API.Controllers;
using ECommerce.Domain.Entity;
using ECommerce.Service.Mapping.Manual;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace ECommerce.Tests.Category;

public class CategoryRegressionTests
{
    [Theory]
    [InlineData("Create")]
    [InlineData("Delete")]
    public void PublicCategoryWritesRequireAdmin(string method)
    {
        var authorization = Assert.Single(typeof(CategoriesController).GetMethod(method)!.GetCustomAttributes(typeof(AuthorizeAttribute), false).Cast<AuthorizeAttribute>());
        Assert.Equal("Admin", authorization.Roles);
    }

    [Fact]
    public void PublicCategoryProjectionOmitsDraftAndDeletedProducts()
    {
        var category = new ECommerce.Domain.Entity.Category
        {
            products = new List<Product>
            {
                new() { Id = 1, Name = "Published", IsPublished = true },
                new() { Id = 2, Name = "Draft", IsPublished = false },
                new() { Id = 3, Name = "Deleted", IsPublished = true, IsDeleted = true }
            }
        };
        Assert.Equal(1, Assert.Single(category.ToDto(publicOnly: true).Products).Id);
        Assert.Equal(3, category.ToDto().Products.Count);
    }

    [Theory]
    [InlineData("[11,2,11]", 11, true)]
    [InlineData("[11,2]", 1, false)]
    [InlineData("invalid", 11, false)]
    [InlineData(null, 11, false)]
    public void SecondaryCategoryUsesExactIntegerMembership(string? json, int categoryId, bool expected)
    {
        Assert.Equal(expected, ProductCategoryMembership.Contains(json, categoryId));
    }

    [Fact]
    public void SlugResolverDisablesSharedAndClientCache()
    {
        var attribute = Assert.Single(typeof(RoutesController).GetMethod("Resolve")!.GetCustomAttributes(typeof(ResponseCacheAttribute), false).Cast<ResponseCacheAttribute>());
        Assert.True(attribute.NoStore);
        Assert.Equal(ResponseCacheLocation.None, attribute.Location);
    }
}
