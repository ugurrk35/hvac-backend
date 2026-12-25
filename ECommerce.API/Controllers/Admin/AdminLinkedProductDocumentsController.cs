using ECommerce.API.Helper;
using ECommerce.Domain.Entity;
using ECommerce.Repository.Data;
using ECommerce.Service.Response;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECommerce.API.Controllers.Admin;

public record ProductDocumentMetadata(string Title, string DocumentType, int SortOrder, bool IsPublished);
public record ProductDocumentListItem(Guid Id, int ProductId, string Title, string DocumentType, int SortOrder, bool IsPublished, string Url, string? MimeType);

[ApiController]
[Route("api/admin/product-documents/product/{productId:int}")]
[Authorize(Roles = "Admin")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminLinkedProductDocumentsController(ApplicationDbContext db) : ControllerBase
{
    public const int MaximumDocuments = 24;
    public static bool ValidMetadata(ProductDocumentMetadata? dto) =>
        dto is not null && !string.IsNullOrWhiteSpace(dto.Title) && dto.Title.Trim().Length <= 200 && !dto.Title.Any(char.IsControl) &&
        dto.DocumentType is "brochure" or "manual" or "product-information" && dto.SortOrder is >= 0 and <= 999;

    public static string FileUrl(Guid id) => $"/api/hvac-product-documents/{id:D}/file";
    private async Task<bool> ProductExists(int id) => await db.Products.AnyAsync(p => p.Id == id && !p.IsDeleted);

    [HttpGet]
    public async Task<IActionResult> List(int productId)
    {
        if (!await ProductExists(productId)) return NotFound();
        var rows = await db.ProductDocuments.AsNoTracking().Where(x => x.ProductId == productId)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).Take(MaximumDocuments)
            .Select(x => new { x.Id, x.ProductId, x.Title, x.DocumentType, x.SortOrder, x.IsPublished, x.LinkUrl, x.MimeType }).ToListAsync();
        return Ok(DataResponse<object>.CreateSuccess(rows.Select(x => new ProductDocumentListItem(x.Id, x.ProductId, x.Title, x.DocumentType, x.SortOrder,
            x.IsPublished, x.LinkUrl ?? FileUrl(x.Id), x.MimeType)).ToArray()));
    }

    [HttpPost]
    [RequestSizeLimit(ProductDocumentFile.MaximumFileSize + 32 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = ProductDocumentFile.MaximumFileSize)]
    public async Task<IActionResult> Add(int productId, [FromForm] string title, [FromForm] string documentType,
        [FromForm] int sortOrder, [FromForm] bool isPublished, [FromForm] bool sourceApproved,
        [FromForm] string? linkUrl, [FromForm] IFormFile? file, CancellationToken cancellationToken)
    {
        var metadata = new ProductDocumentMetadata(title, documentType, sortOrder, isPublished);
        if (!ValidMetadata(metadata) || !sourceApproved || (file is null) == string.IsNullOrWhiteSpace(linkUrl))
            return BadRequest(DataResponse<object>.CreateFailure("Geçerli başlık, belge türü, üretici/onaylı kaynak ve tek bir dosya veya HTTPS bağlantısı gerekli."));
        if (!await ProductExists(productId)) return NotFound();
        var external = file is null ? ProductDocumentFile.SafeManufacturerUrl(linkUrl) : null;
        var upload = file is null ? null : await ProductDocumentFile.ReadAsync(file, cancellationToken);
        if (external is null && upload is null)
            return BadRequest(DataResponse<object>.CreateFailure("Geçerli HTTPS bağlantısı veya en fazla 10 MB PDF, JPG, PNG, WebP dosyası gerekli."));
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken);
        if (!await ProductExists(productId)) return NotFound();
        if (await db.ProductDocuments.CountAsync(x => x.ProductId == productId, cancellationToken) >= MaximumDocuments)
            return BadRequest(DataResponse<object>.CreateFailure("En fazla 24 doküman eklenebilir."));
        var row = new ProductDocument { Id = Guid.NewGuid(), ProductId = productId, Title = title.Trim(), DocumentType = documentType,
            SortOrder = sortOrder, IsPublished = isPublished, LinkUrl = external, MimeType = upload?.Mime, FileBytes = upload?.Bytes };
        db.ProductDocuments.Add(row);
        try { await db.SaveChangesAsync(cancellationToken); await tx.CommitAsync(cancellationToken); }
        catch (DbUpdateException) { return Conflict(DataResponse<object>.CreateFailure("Doküman kaydedilemedi; listeyi yenileyin.")); }
        catch (Npgsql.PostgresException e) when (e.SqlState == Npgsql.PostgresErrorCodes.SerializationFailure) { return Conflict(); }
        return Ok(DataResponse<object>.CreateSuccess(new ProductDocumentListItem(row.Id, row.ProductId, row.Title, row.DocumentType, row.SortOrder, row.IsPublished, row.LinkUrl ?? FileUrl(row.Id), row.MimeType)));
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(int productId, Guid id, [FromBody] ProductDocumentMetadata dto)
    {
        if (!ValidMetadata(dto)) return BadRequest(DataResponse<object>.CreateFailure("Geçersiz doküman bilgileri."));
        if (!await ProductExists(productId)) return NotFound();
        var row = await db.ProductDocuments.FirstOrDefaultAsync(x => x.ProductId == productId && x.Id == id);
        if (row is null) return NotFound();
        row.Title = dto.Title.Trim(); row.DocumentType = dto.DocumentType; row.SortOrder = dto.SortOrder; row.IsPublished = dto.IsPublished;
        await db.SaveChangesAsync();
        return Ok(DataResponse<object>.CreateSuccess(new ProductDocumentListItem(row.Id, row.ProductId, row.Title, row.DocumentType, row.SortOrder, row.IsPublished, row.LinkUrl ?? FileUrl(row.Id), row.MimeType)));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Remove(int productId, Guid id)
    {
        if (!await ProductExists(productId)) return NotFound();
        var row = await db.ProductDocuments.FirstOrDefaultAsync(x => x.ProductId == productId && x.Id == id);
        if (row is null) return NotFound();
        db.ProductDocuments.Remove(row); await db.SaveChangesAsync();
        return NoContent();
    }
}
