namespace ECommerce.Domain.Entity;

/// <summary>Read-only historical journal for filtered bulk catalogue operations.</summary>
public sealed class ProductBulkChangeAudit
{
    public Guid Id { get; set; }
    public string ActorId { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public string RequestJson { get; set; } = string.Empty;
    public string ChangesJson { get; set; } = string.Empty;
}
