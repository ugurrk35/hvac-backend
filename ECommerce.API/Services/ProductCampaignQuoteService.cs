using ECommerce.Domain.Entity;
using ECommerce.Repository.Data;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Globalization;

namespace ECommerce.API.Services;

public sealed class ProductCampaignQuoteService(ApplicationDbContext db)
{
    internal static StringComparer LocationComparer { get; } = StringComparer.Create(CultureInfo.GetCultureInfo("tr-TR"), true);
    internal static string? NormalizeLocation(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().Normalize();
    public async Task<ProductCampaignPackage?> GetActivePackageByIdAsync(int packageId, CancellationToken cancellationToken = default) =>
        await db.ProductCampaignPackages.AsNoTracking()
            .Include(item => item.LocationRules.Where(rule => rule.IsActive && !rule.IsDeleted))
            .Include(item => item.LookupGroups.Where(group => group.IsActive && !group.IsDeleted))
                .ThenInclude(group => group.Options.Where(option => option.IsActive && !option.IsDeleted))
            .FirstOrDefaultAsync(item => item.Id == packageId && item.IsActive && !item.IsDeleted, cancellationToken);

    public async Task<IReadOnlyList<ProductCampaignPackage>> GetActivePackagesAsync(int? productId, CancellationToken cancellationToken = default)
    {
        if (!productId.HasValue || productId <= 0) return [];
        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(item => item.Id == productId && item.IsActive && item.IsPublished && !item.IsDeleted, cancellationToken);
        if (product == null) return [];
        List<int> packageIds;
        try { packageIds = JsonSerializer.Deserialize<List<int>>(product.CampaignPackageIdsJson ?? "[]") ?? []; }
        catch (JsonException) { packageIds = []; }
        if (packageIds.Count == 0) return [];
        return await db.ProductCampaignPackages.AsNoTracking()
            .Include(item => item.LocationRules.Where(rule => rule.IsActive && !rule.IsDeleted))
            .Include(item => item.LookupGroups.Where(group => group.IsActive && !group.IsDeleted))
                .ThenInclude(group => group.Options.Where(option => option.IsActive && !option.IsDeleted))
            .Where(item => packageIds.Contains(item.Id) && item.IsActive && !item.IsDeleted)
            .OrderBy(item => item.SortOrder).ThenBy(item => item.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<ProductCampaignQuoteResult> QuoteAsync(int packageId, ProductCampaignQuoteRequest request, CancellationToken cancellationToken = default)
    {
        var package = await db.ProductCampaignPackages.AsNoTracking()
            .Include(item => item.LocationRules.Where(rule => rule.IsActive && !rule.IsDeleted))
            .Include(item => item.LookupGroups.Where(group => group.IsActive && !group.IsDeleted))
                .ThenInclude(group => group.Options.Where(option => option.IsActive && !option.IsDeleted))
            .FirstOrDefaultAsync(item => item.Id == packageId && item.IsActive && !item.IsDeleted, cancellationToken)
            ?? throw new ArgumentException("Kampanya paketi bulunamadı.");

        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(item => item.Id == request.ProductId && item.IsActive && item.IsPublished && !item.IsDeleted, cancellationToken)
            ?? throw new ArgumentException("Bu ürün şu anda kampanyalı satın almaya uygun değil.");
        List<int> allowedPackageIds;
        try { allowedPackageIds = JsonSerializer.Deserialize<List<int>>(product.CampaignPackageIdsJson ?? "[]") ?? []; }
        catch (JsonException) { allowedPackageIds = []; }
        if (!allowedPackageIds.Contains(packageId)) throw new ArgumentException("Bu montaj paketi seçili ürün için tanımlı değil.");

        var city = NormalizeLocation(request.City);
        var district = NormalizeLocation(request.District);
        if (city == null || city.Length > 100 || district?.Length > 100)
            throw new ArgumentException("Geçerli bir şehir ve ilçe seçmelisiniz.");
        var cityRules = package.LocationRules.Where(rule => LocationComparer.Equals(NormalizeLocation(rule.City), city)).ToList();
        var exactRules = cityRules.Where(rule => district != null && LocationComparer.Equals(NormalizeLocation(rule.District), district)).ToList();
        var matching = exactRules.Count > 0 ? exactRules : cityRules.Where(rule => NormalizeLocation(rule.District) == null).ToList();
        if (matching.Count != 1)
            throw new ArgumentException(matching.Count == 0 ? "Seçtiğiniz lokasyon bu kampanya için uygun değil." : "Bu lokasyon için birden fazla fiyat tanımlanmış; lütfen destek ile görüşün.");
        var location = matching[0];
        var optionIds = (request.OptionIds ?? []).Where(id => id > 0).Distinct().ToHashSet();
        var allOptions = package.LookupGroups.SelectMany(group => group.Options).ToList();
        if (optionIds.Any(id => allOptions.All(option => option.Id != id)))
            throw new ArgumentException("Geçersiz kampanya seçeneği gönderildi.");
        var selections = new List<ProductCampaignQuoteSelection>();
        foreach (var group in package.LookupGroups.OrderBy(item => item.SortOrder).ThenBy(item => item.Id))
        {
            var selectedOptions = group.Options.Where(option => optionIds.Contains(option.Id)).ToList();
            if (selectedOptions.Count > 1) throw new ArgumentException($"{group.Label} için yalnızca bir seçim yapabilirsiniz.");
            var selected = selectedOptions.SingleOrDefault();
            if (selected == null) selected = group.Options.OrderByDescending(option => option.IsDefault).ThenBy(option => option.SortOrder).FirstOrDefault();
            if (group.IsRequired && selected == null) throw new ArgumentException($"{group.Label} seçimi zorunludur.");
            if (selected != null) selections.Add(new ProductCampaignQuoteSelection(group.Id, group.Code, group.Label, selected.Id, selected.Label, selected.PriceAdjustment));
        }

        // StartingPrice is the campaign's product-inclusive base price. Adding the
        // product price again here doubles the advertised campaign amount.
        var startingPrice = product.CampaignStartingPrice ?? package.StartingPrice;
        var total = startingPrice + location.PriceAdjustment + selections.Sum(item => item.PriceAdjustment);
        if (total < 0) throw new ArgumentException("Kampanya toplamı geçersiz.");
        return new ProductCampaignQuoteResult(package.Id, product.Id, package.Title, startingPrice, city, district, location.PriceAdjustment, selections, total);
    }
}

public sealed record ProductCampaignQuoteRequest(int ProductId, string? City, string? District, IReadOnlyList<int>? OptionIds);
public sealed record ProductCampaignQuoteSelection(int GroupId, string Code, string GroupLabel, int OptionId, string OptionLabel, decimal PriceAdjustment);
public sealed record ProductCampaignQuoteResult(int PackageId, int ProductId, string Title, decimal StartingPrice, string City, string? District, decimal LocationAdjustment, IReadOnlyList<ProductCampaignQuoteSelection> Selections, decimal Total);
