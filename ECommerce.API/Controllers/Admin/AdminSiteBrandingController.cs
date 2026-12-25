using ECommerce.API.Helper;
using ECommerce.Domain.Entity;
using ECommerce.Repository.Data;
using ECommerce.Service.Response;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECommerce.API.Controllers.Admin;

[ApiController]
[Route("api/admin/site-branding")]
[Authorize(Roles = "Admin")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminSiteBrandingController(ApplicationDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct) =>
        Ok(DataResponse<SiteBrandingDto>.CreateSuccess(await SiteBrandingController.Current(db, ct)));

    [HttpPost("logo")]
    [RequestSizeLimit(SiteLogoFile.MaximumBytes + 32 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = SiteLogoFile.MaximumBytes)]
    public async Task<IActionResult> Upload([FromForm] IFormFile? file, [FromForm] Guid? expectedVersion, CancellationToken ct)
    {
        var bytes = await SiteLogoFile.NormalizeAsync(file, ct);
        if (bytes is null) return BadRequest(DataResponse<object>.CreateFailure("En fazla 5 MB ve 2048 x 2048 boyutunda geçerli PNG, JPG veya WebP görseli gerekli."));
        var row = await db.SiteBrandings.SingleOrDefaultAsync(x => x.Id == SiteBranding.SingletonId, ct);
        if (row?.Version != expectedVersion) return Stale();
        if (row is null) { row = new SiteBranding(); db.SiteBrandings.Add(row); }
        row.Version = Guid.NewGuid(); row.LogoPng = bytes;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return Stale(); }
        return Ok(DataResponse<SiteBrandingDto>.CreateSuccess(new(true, row.Version)));
    }

    [HttpDelete("logo")]
    public async Task<IActionResult> Reset([FromQuery] Guid expectedVersion, CancellationToken ct)
    {
        var row = await db.SiteBrandings.SingleOrDefaultAsync(x => x.Id == SiteBranding.SingletonId, ct);
        if (row is null || row.Version != expectedVersion) return Stale();
        db.SiteBrandings.Remove(row);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return Stale(); }
        return Ok(DataResponse<SiteBrandingDto>.CreateSuccess(new(false, null)));
    }

    private IActionResult Stale() => Conflict(DataResponse<object>.CreateFailure("Logo başka bir oturumda değişmiş olabilir. Sayfayı yenileyin."));
}
