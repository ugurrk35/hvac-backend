using ECommerce.API.Controllers.Admin;
using ECommerce.API.Helper;
using ECommerce.Repository.Data;
using ECommerce.Service.Response;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECommerce.API.Controllers;

[ApiController]
[Route("api/hvac-product-documents")]
[AllowAnonymous]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class HvacProductDocumentsController(ApplicationDbContext db) : ControllerBase
{
    [HttpGet("product/{productId:int}")]
    public async Task<IActionResult> List(int productId)
    {
        if (!await db.Products.AnyAsync(p => p.Id == productId && p.IsPublished && !p.IsDeleted)) return NotFound();
        var records = await db.ProductDocuments.AsNoTracking()
            .Where(x => x.ProductId == productId && x.Product.IsPublished && !x.Product.IsDeleted && x.IsPublished)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).Take(AdminLinkedProductDocumentsController.MaximumDocuments)
            .Select(x => new { x.Id, x.ProductId, x.Title, x.DocumentType, x.SortOrder, x.LinkUrl, x.MimeType, hasFile = x.FileBytes != null }).ToListAsync();
        return Ok(DataResponse<object>.CreateSuccess(records.Select(x =>
                new { x.Id, x.ProductId, x.Title, x.DocumentType, x.SortOrder, url = x.hasFile ? AdminLinkedProductDocumentsController.FileUrl(x.Id) : ProductDocumentFile.SafeManufacturerUrl(x.LinkUrl), x.MimeType })
            .Where(x => x.url != null).ToArray()));
    }

    [HttpGet("{id:guid}/file")]
    public async Task<IActionResult> Download(Guid id)
    {
        var row = await db.ProductDocuments.AsNoTracking()
            .Where(x => x.Id == id && x.IsPublished && x.Product.IsPublished && !x.Product.IsDeleted && x.FileBytes != null)
            .Select(x => new { x.FileBytes, x.MimeType }).FirstOrDefaultAsync();
        if (row?.FileBytes is null || row.MimeType is not ("application/pdf" or "image/jpeg" or "image/png" or "image/webp")) return NotFound();
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Content-Security-Policy"] = "sandbox; default-src 'none'";
        return File(row.FileBytes, row.MimeType, "document-" + id.ToString("N") + ProductDocumentFile.ExtensionForMime(row.MimeType));
    }
}
