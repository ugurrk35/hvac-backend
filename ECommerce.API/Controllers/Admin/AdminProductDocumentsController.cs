using ECommerce.Service.Response;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECommerce.API.Controllers.Admin;

[ApiController]
[Route("api/admin/product-documents")]
[Authorize(Roles = "Admin")]
public class AdminProductDocumentsController : ControllerBase
{
    private readonly IWebHostEnvironment _environment;
    public AdminProductDocumentsController(IWebHostEnvironment environment) => _environment = environment;

    [HttpPost("upload")]
    [RequestSizeLimit(ECommerce.API.Helper.ProductDocumentFile.MaximumFileSize + 32 * 1024)]
    public async Task<ActionResult> Upload([FromForm] IFormFile file)
    {
        var validated = await ECommerce.API.Helper.ProductDocumentFile.ReadAsync(file, HttpContext.RequestAborted);
        if (validated is null) return BadRequest(DataResponse<object>.CreateFailure("Geçerli PDF, JPG, PNG veya WEBP dosyası gerekli; en fazla 10 MB."));
        var (bytes, mime, extension) = validated.Value;
        var webRoot = _environment.WebRootPath ?? Path.Combine(_environment.ContentRootPath, "wwwroot");
        var directory = Path.Combine(webRoot, "uploads", "product-documents");
        Directory.CreateDirectory(directory);
        var savedName = $"{Guid.NewGuid():N}{extension}";
        await System.IO.File.WriteAllBytesAsync(Path.Combine(directory, savedName), bytes, HttpContext.RequestAborted);

        return Ok(DataResponse<object>.CreateSuccess(new {
            url = $"/uploads/product-documents/{savedName}", fileName = Path.GetFileName(file.FileName),
            documentType = mime == "application/pdf" ? "PDF" : "Görsel"
        }));
    }
}
