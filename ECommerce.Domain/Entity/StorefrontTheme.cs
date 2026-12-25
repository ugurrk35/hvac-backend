namespace ECommerce.Domain.Entity;

// Default theme is represented by no overrides; published values and draft are intentionally separate.
public sealed class StorefrontTheme
{
    public const int SingletonId = 1;
    public int Id { get; set; } = SingletonId;
    public Guid Version { get; set; }
    public Guid? PublishedVersion { get; set; }
    public string ActiveMode { get; set; } = "default";
    public string DraftColors { get; set; } = "{}";
    public string PublishedColors { get; set; } = "{}";
    public DateTime? PublishedAt { get; set; }
}
