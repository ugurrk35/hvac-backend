namespace ECommerce.Domain.Entity;

/// <summary>Product-bound technical document; payload is stored privately until publication.</summary>
public sealed class ProductDocument
{
    public Guid Id { get; set; }
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public string Title { get; set; } = "";
    public string DocumentType { get; set; } = "";
    public int SortOrder { get; set; }
    public bool IsPublished { get; set; }
    public string? LinkUrl { get; set; }
    public string? MimeType { get; set; }
    public byte[]? FileBytes { get; set; }
}
