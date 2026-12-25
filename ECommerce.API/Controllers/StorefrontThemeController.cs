using ECommerce.API.Helper;
using ECommerce.Domain.Entity;
using ECommerce.Repository.Data;
using ECommerce.Service.Response;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECommerce.API.Controllers;

public sealed record PublicStorefrontThemeDto(string Mode, Guid? Version, IReadOnlyDictionary<string, string> Colors);
public sealed record AdminStorefrontThemeDto(string ActiveMode, Guid? Version, IReadOnlyDictionary<string, string> DraftColors,
    IReadOnlyDictionary<string, string> PublishedColors, IReadOnlyList<ThemeToken> Tokens, Guid? PublishedVersion, DateTime? PublishedAt);

[ApiController]
[Route("api/storefront-theme")]
[AllowAnonymous]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class StorefrontThemeController(ApplicationDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var row = await db.StorefrontThemes.AsNoTracking().Where(x => x.Id == StorefrontTheme.SingletonId)
            .Select(x => new { x.ActiveMode, x.PublishedVersion, x.PublishedColors }).SingleOrDefaultAsync(ct);
        var mode = row?.ActiveMode == "custom" ? "custom" : "default";
        var colors = mode == "custom" ? StorefrontThemePalette.ReadStored(row!.PublishedColors) : new Dictionary<string,string>();
        return Ok(DataResponse<PublicStorefrontThemeDto>.CreateSuccess(new(mode, row?.PublishedVersion, colors)));
    }
}
