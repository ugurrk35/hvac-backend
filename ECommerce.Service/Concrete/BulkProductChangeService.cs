using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using ECommerce.Domain.Entity;
using ECommerce.Repository.Data;
using ECommerce.Service.Abstract;
using ECommerce.Service.Dtos.ProductDtos;
using Microsoft.EntityFrameworkCore;

namespace ECommerce.Service.Concrete;

/// <summary>The preview is read-only; a serializable transaction recomputes the exact target and state before writing.</summary>
public sealed class BulkProductChangeService(ApplicationDbContext db, IProductService productService)
{
    public sealed record Result(int Status, string Message, BulkProductPreviewDto? Preview = null, Guid? AuditId = null);
    private sealed record VariantState(int Id, decimal Price, DateTime? ModifiedAt);
    private sealed record TargetState(int Id, string Name, decimal BasePrice, decimal? DiscountPrice, int Quantity,
        DateTime? ModifiedAt, VariantState[] Variants);

    public async Task<Result> RunAsync(BulkUpdateProductsByFilterDto request, string actor, bool apply,
        CancellationToken cancellationToken = default)
    {
        if (!request.IsValid() || string.IsNullOrWhiteSpace(actor) || (apply &&
            (request.PreviewFingerprint is null || request.PreviewFingerprint.Length != 64)))
            return new(400, "Geçerli bir filtre, fiyat/stok ve eşleşen ürün sayısı gereklidir. Önizleme olmadan güncelleme yapılamaz.");
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var (products, count) = await productService.GetPagedProductsAsync(request.Filter!.ToProductFilter());
            if (count == 0) return new(apply ? 409 : 404, "Bu filtrelerle eşleşen ürün bulunamadı.");
            if (count > 500) return new(400, "Tek seferde en fazla 500 ürün güncellenebilir.");
            if (count != request.ExpectedCount || products.Count != count || products.Select(p => p.Id).Distinct().Count() != count)
                return new(409, "Filtre sonucu değişti. Listeyi yenileyip yeniden önizleyin.");
            var targets = products.OrderBy(p => p.Id).ToArray();
            var ids = targets.Select(p => p.Id).ToArray();
            var variants = request.BasePrice.HasValue
                ? await db.ProductAttributeCombinations.Where(c => ids.Contains(c.ProductId) && c.IsActive && !c.IsDeleted && c.Price > 0)
                    .OrderBy(c => c.Id).ToListAsync(cancellationToken)
                : new List<ProductAttributeCombination>();
            var variantsByProduct = variants.ToLookup(c => c.ProductId);
            TargetState[] Snapshot() => targets.Select(p => new TargetState(p.Id, p.Name, p.BasePrice, p.DiscountPrice, p.Quantity,
                p.LastModifiedAt, variantsByProduct[p.Id].Select(c => new VariantState(c.Id, c.Price, c.LastModifiedAt)).ToArray())).ToArray();
            var before = Snapshot();
            var requestJson = JsonSerializer.Serialize(new { request.Filter, request.BasePrice, request.Quantity, request.ExpectedCount });
            var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { actor, requestJson, before })));
            if (request.BasePrice.HasValue && targets.Any(p => variantsByProduct[p.Id].Any(c =>
                c.Price + request.BasePrice.Value - p.BasePrice <= 0)))
                return new(400, "Bu temel fiyat bazı varyant fiyatlarını sıfır veya negatif yapar. İşlem iptal edildi.");

            if (!apply)
            {
                var preview = new BulkProductPreviewDto(count, fingerprint, targets.Select(p =>
                    new BulkProductPreviewItem(p.Id, p.Name, p.BasePrice, p.DiscountPrice, p.Quantity)).ToArray());
                await transaction.CommitAsync(cancellationToken);
                return new(200, "Önizleme hazır.", preview);
            }
            if (!string.Equals(request.PreviewFingerprint, fingerprint, StringComparison.Ordinal))
                return new(409, "Önizleme artık geçerli değil. Fiyat, stok veya hedefler değişti; yeniden önizleyin.");

            foreach (var product in targets)
            {
                if (request.BasePrice.HasValue)
                {
                    var difference = request.BasePrice.Value - product.BasePrice;
                    product.BasePrice = request.BasePrice.Value;
                    product.DiscountPrice = null;
                    foreach (var variant in variantsByProduct[product.Id]) variant.Price += difference;
                }
                if (request.Quantity.HasValue) product.Quantity = request.Quantity.Value;
                product.LastModifiedAt = DateTime.UtcNow;
            }

            // Persist before/after prices and affected IDs with the same transaction as the changes.
            var audit = new ProductBulkChangeAudit
            {
                Id = Guid.NewGuid(), ActorId = actor, CreatedUtc = DateTime.UtcNow,
                RequestJson = requestJson, ChangesJson = JsonSerializer.Serialize(new { before, after = Snapshot() })
            };
            db.ProductBulkChangeAudits.Add(audit);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(200, $"{count} ürün güncellendi.", AuditId: audit.Id);
        }
        catch (Exception error) when (error is DbUpdateConcurrencyException || IsSerializationFailure(error))
        {
            db.ChangeTracker.Clear();
            return new(409, "Eş zamanlı katalog değişikliği nedeniyle işlem iptal edildi. Yeniden önizleyin.");
        }
    }

    private static bool IsSerializationFailure(Exception error) =>
        error is Npgsql.PostgresException pg && pg.SqlState == "40001" ||
        error.InnerException is not null && IsSerializationFailure(error.InnerException);
}
