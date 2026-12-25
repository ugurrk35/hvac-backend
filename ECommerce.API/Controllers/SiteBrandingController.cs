using ECommerce.Domain.Entity;
using ECommerce.Repository.Data;
using ECommerce.Service.Response;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECommerce.API.Controllers;

public record SiteBrandingDto(bool HasLogo, Guid? Version);

[ApiController]
[Route("api/site-branding")]
[AllowAnonymous]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class SiteBrandingController(ApplicationDbContext db) : ControllerBase
{
    internal static async Task<SiteBrandingDto> Current(ApplicationDbContext db, CancellationToken ct)
    {
        var version = await db.SiteBrandings.AsNoTracking().Where(x => x.Id == SiteBranding.SingletonId)
            .Select(x => (Guid?)x.Version).SingleOrDefaultAsync(ct);
        return new(version.HasValue, version);
    }

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct) => Ok(DataResponse<SiteBrandingDto>.CreateSuccess(await Current(db, ct)));

    [HttpGet("logo/{version:guid}")]
    public async Task<IActionResult> Logo(Guid version, CancellationToken ct)
    {
        var bytes = await db.SiteBrandings.AsNoTracking().Where(x => x.Id == SiteBranding.SingletonId && x.Version == version)
            .Select(x => x.LogoPng).SingleOrDefaultAsync(ct);
        if (bytes is null) return NotFound();
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Content-Security-Policy"] = "sandbox; default-src 'none'";
        return File(bytes, "image/png");
    }
}
