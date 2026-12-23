namespace ECommerce.Domain.Entity;

public static class ProductCategoryMembership
{
    public static bool Contains(string? json, int categoryId)
    {
        if (categoryId <= 0) return false;
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<int>>(json ?? "[]")?.Contains(categoryId) == true;
        }
        catch (System.Text.Json.JsonException) { return false; }
    }
}
