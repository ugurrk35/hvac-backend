using ECommerce.API.Helper;
using ECommerce.Domain.Entity;
using ECommerce.Repository.Data;
using ECommerce.Service.Response;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ECommerce.API.Controllers.Admin;

public sealed record ThemeDraftRequest(Guid? ExpectedVersion, Dictionary<string, string>? Colors);
public sealed record ThemePublishRequest(Guid? ExpectedVersion, string? Mode);

[ApiController]
[Route("api/admin/storefront-theme")]
[Authorize(Roles = "Admin")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminStorefrontThemeController(ApplicationDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var row = await db.StorefrontThemes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == StorefrontTheme.SingletonId, ct);
        return Result(row);
    }

    [HttpPut("draft")]
    [RequestSizeLimit(128 * 1024)]
    public async Task<IActionResult> SaveDraft([FromBody] ThemeDraftRequest request, CancellationToken ct)
    {
        if (!StorefrontThemePalette.TryNormalize(request.Colors, out var safe))
            return BadRequest(DataResponse<object>.CreateFailure("Geçersiz tema renkleri veya izin verilmeyen renk anahtarı."));
        var row = await db.StorefrontThemes.SingleOrDefaultAsync(x => x.Id == StorefrontTheme.SingletonId, ct);
        if (row?.Version != request.ExpectedVersion) return Stale();
        if (row is null) { row = new StorefrontTheme(); db.StorefrontThemes.Add(row); }
        row.DraftColors = StorefrontThemePalette.Serialize(safe);
        row.Version = Guid.NewGuid();
        return await Commit(row, ct);
    }

    [HttpPost("publish")]
    [RequestSizeLimit(4096)]
    public async Task<IActionResult> Publish([FromBody] ThemePublishRequest request, CancellationToken ct)
    {
        if (request.Mode is not ("default" or "custom"))
            return BadRequest(DataResponse<object>.CreateFailure("Tema modu default veya custom olmalıdır."));
        var row = await db.StorefrontThemes.SingleOrDefaultAsync(x => x.Id == StorefrontTheme.SingletonId, ct);
        if (row?.Version != request.ExpectedVersion) return Stale();
        if (row is null)
        {
            if (request.Mode == "custom")
                return BadRequest(DataResponse<object>.CreateFailure("Önce özel tema taslağını kaydedin."));
            return Result(null); // already default; no unnecessary write
        }
        row.ActiveMode = request.Mode;
        row.PublishedColors = request.Mode == "custom"
            ? StorefrontThemePalette.Serialize(StorefrontThemePalette.ReadStored(row.DraftColors)) : "{}";
        row.Version = Guid.NewGuid();
        row.PublishedVersion = row.Version;
        row.PublishedAt = DateTime.UtcNow;
        return await Commit(row, ct);
    }

    private async Task<IActionResult> Commit(StorefrontTheme row, CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Stale(); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }) { return Stale(); }
        return Result(row);
    }

    private IActionResult Result(StorefrontTheme? row) => Ok(DataResponse<AdminStorefrontThemeDto>.CreateSuccess(
        new(row?.ActiveMode == "custom" ? "custom" : "default", row?.Version,
            StorefrontThemePalette.ReadStored(row?.DraftColors), row?.ActiveMode == "custom"
                ? StorefrontThemePalette.ReadStored(row.PublishedColors) : new Dictionary<string,string>(),
            StorefrontThemePalette.Tokens, row?.PublishedVersion, row?.PublishedAt)));

    private IActionResult Stale() => Conflict(DataResponse<object>.CreateFailure("Tema başka bir oturumda değiştirildi. Sayfayı yenileyin."));
}
