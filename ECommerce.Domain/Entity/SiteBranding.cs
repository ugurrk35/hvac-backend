namespace ECommerce.Domain.Entity;

/// <summary>Single current storefront logo; persisted with the database rather than the container filesystem.</summary>
public sealed class SiteBranding
{
    public const int SingletonId = 1;
    public int Id { get; set; } = SingletonId;
    public Guid Version { get; set; }
    public byte[] LogoPng { get; set; } = [];
}
