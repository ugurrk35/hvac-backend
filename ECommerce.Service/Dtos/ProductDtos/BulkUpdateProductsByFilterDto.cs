using System.Text.Json.Serialization;

namespace ECommerce.Service.Dtos.ProductDtos;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class BulkProductFilterDto
{
    public string? SearchTerm { get; set; }
    public int? CategoryId { get; set; }
    public bool? IsPublished { get; set; }
    public bool? InStock { get; set; }
    public decimal? MinPrice { get; set; }
    public decimal? MaxPrice { get; set; }
    public string? Brand { get; set; }

    public bool IsValid() =>
        (CategoryId is null or > 0) && (MinPrice is null or >= 0) && (MaxPrice is null or >= 0)
        && (!MinPrice.HasValue || !MaxPrice.HasValue || MinPrice <= MaxPrice)
        && (SearchTerm?.Length ?? 0) <= 250 && (Brand?.Length ?? 0) <= 250
        && (!string.IsNullOrWhiteSpace(SearchTerm) || CategoryId.HasValue || IsPublished.HasValue ||
            InStock.HasValue || MinPrice.HasValue || MaxPrice.HasValue || !string.IsNullOrWhiteSpace(Brand));

    public ProductFilterDto ToProductFilter() => new()
    {
        SearchTerm = SearchTerm?.Trim(), CategoryId = CategoryId, IsPublished = IsPublished,
        InStock = InStock, MinPrice = MinPrice, MaxPrice = MaxPrice, Brand = Brand?.Trim(),
        PageNumber = 1, PageSize = 501, SortBy = "name", SortOrder = "asc"
    };
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class BulkUpdateProductsByFilterDto
{
    public BulkProductFilterDto? Filter { get; set; }
    public decimal? BasePrice { get; set; }
    public int? Quantity { get; set; }
    public int ExpectedCount { get; set; }
    public string? PreviewFingerprint { get; set; }

    public bool IsValid() =>
        Filter?.IsValid() == true && ExpectedCount is >= 1 and <= 500 &&
        (BasePrice.HasValue || Quantity.HasValue) &&
        (BasePrice is null or >= 0.01m) && (BasePrice is null or <= 9999999999999999.99m) &&
        (!BasePrice.HasValue || decimal.Round(BasePrice.Value, 2) == BasePrice.Value) &&
        (Quantity is null or >= 0);
}

public sealed record BulkProductPreviewItem(int Id, string Name, decimal BasePrice, decimal? DiscountPrice, int Quantity);
public sealed record BulkProductPreviewDto(int Count, string Fingerprint, IReadOnlyList<BulkProductPreviewItem> Products);
