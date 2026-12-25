using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using ECommerce.API.Controllers;
using ECommerce.API.Controllers.Admin;
using ECommerce.API.Helper;
using ECommerce.Domain.Interfaces;
using ECommerce.Repository.Data;
using ECommerce.Service.Response;
using equals.Domain.Interfaces;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using Moq;
using Npgsql;
using Xunit;

namespace ECommerce.Tests.Branding;

public sealed class StorefrontThemeTests
{
    public sealed class IsolatedThemeFactAttribute : FactAttribute
    {
        public IsolatedThemeFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HVAC_THEME_TEST_DATABASE")))
                Skip = "Requires isolated local PostgreSQL.";
        }
    }

    [Fact]
    public void CatalogAndValidationAreBounded()
    {
        Assert.True(StorefrontThemePalette.Tokens.Count > 20);
        Assert.Equal(StorefrontThemePalette.Tokens.Count, StorefrontThemePalette.Tokens.Select(t => t.Key).Distinct().Count());
        var key = StorefrontThemePalette.Tokens[0].Key;
        Assert.True(StorefrontThemePalette.TryNormalize(new Dictionary<string,string>{{key,"#abcdef12"}},out var colors));
        Assert.Equal("#ABCDEF12", colors[key]);
        Assert.True(StorefrontThemePalette.TryNormalize(new Dictionary<string,string>(), out var empty));
        Assert.Empty(empty);
        foreach (var bad in new[] { "#abc", "#1234567", "#123456\n", " #123456", "red", "url(https://evil.invalid/)", "#123456;display:none", "#12345G" })
            Assert.False(StorefrontThemePalette.TryNormalize(new Dictionary<string,string>{{key,bad}},out _));
        Assert.False(StorefrontThemePalette.TryNormalize(new Dictionary<string,string>{{"theme-unknown","#123456"}},out _));
        Assert.False(StorefrontThemePalette.TryNormalize(null,out _));
        Assert.Empty(StorefrontThemePalette.ReadStored("{\"theme-unknown\":\"#ABCDEF\"}"));
        Assert.Empty(StorefrontThemePalette.ReadStored("{broken"));
        Assert.Equal("Admin", typeof(AdminStorefrontThemeController).GetCustomAttributes(typeof(AuthorizeAttribute), false).Cast<AuthorizeAttribute>().Single().Roles);
        Assert.Single(typeof(StorefrontThemeController).GetCustomAttributes(typeof(AllowAnonymousAttribute), false));
    }

    [IsolatedThemeFact]
    public async Task PostgresMigrationHttpAuthDraftPublishResetAndRestart()
    {
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("HVAC_THEME_TEST_DATABASE"));
        Assert.Equal("127.0.0.1", cs.Host);
        Assert.StartsWith("hvac_theme_test_", cs.Database);
        Assert.True(cs.Port >= 20000);
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(cs.ConnectionString).Options;
        var user = new Mock<ICurrentUserService>(); user.SetupGet(x => x.UserId).Returns("qa");
        var clock = new Mock<IDateTime>(); clock.SetupGet(x => x.Now).Returns(() => DateTime.UtcNow);
        await using (var db = new ApplicationDbContext(options,user.Object,clock.Object))
        {
            Assert.Contains("20261225000500_AddStorefrontTheme", db.Database.GetMigrations());
            Assert.False(db.Database.HasPendingModelChanges());
            await db.Database.EnsureCreatedAsync();
            await db.Database.ExecuteSqlRawAsync("DROP TABLE \"StorefrontThemes\"");
            var migration = new ECommerce.Repository.Migrations.AddStorefrontTheme();
            foreach (var sql in db.GetService<IMigrationsSqlGenerator>().Generate(migration.UpOperations,db.Model))
                await db.Database.ExecuteSqlRawAsync(sql.CommandText);
        }

        var key = StorefrontThemePalette.Tokens[0].Key;
        var admin = "/api/admin/storefront-theme";
        var pub = "/api/storefront-theme";
        var signingKey = new SymmetricSecurityKey(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        string Token(string role) => new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: "isolated-qa", audience: "isolated-qa", claims: [new Claim(ClaimTypes.Role, role)],
            expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256)));

        async Task<WebApplication> Host()
        {
            var b = WebApplication.CreateBuilder();
            b.WebHost.UseUrls("http://127.0.0.1:0");
            b.Services.AddDbContext<ApplicationDbContext>(o => o.UseNpgsql(cs.ConnectionString));
            b.Services.AddSingleton(user.Object);
            b.Services.AddSingleton(clock.Object);
            b.Services.AddControllers().AddApplicationPart(typeof(StorefrontThemeController).Assembly);
            b.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
                o.TokenValidationParameters = new TokenValidationParameters {
                    ValidIssuer="isolated-qa", ValidAudience="isolated-qa", IssuerSigningKey=signingKey,
                    ValidateIssuerSigningKey=true, ValidateLifetime=true
                });
            b.Services.AddAuthorization();
            var app = b.Build();
            // Only unrelated routes are synthetic; every theme request executes the real MVC, auth, EF and PG stack.
            app.Use(async (context, next) => {
                var path = context.Request.Path;
                if (path.StartsWithSegments("/api/storefront-theme") || path.StartsWithSegments("/api/admin/storefront-theme"))
                    await next();
                else context.Response.StatusCode = 404;
            });
            app.UseAuthentication(); app.UseAuthorization(); app.MapControllers();
            await app.StartAsync(); return app;
        }
        HttpClient Client(WebApplication app, string? role = null)
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            var c = new HttpClient { BaseAddress = new Uri(address) };
            if (role is not null) c.DefaultRequestHeaders.Authorization = new("Bearer", Token(role));
            return c;
        }
        static async Task<T> Read<T>(HttpResponseMessage r)
        {
            Assert.Equal(HttpStatusCode.OK,r.StatusCode);
            Assert.True(r.Headers.CacheControl?.NoStore);
            var e = await r.Content.ReadFromJsonAsync<DataResponse<T>>();
            Assert.True(e!.Success);
            return e.Data!;
        }

        await using (var app = await Host())
        {
            using var anon = Client(app); using var customer = Client(app,"Customer"); using var manager = Client(app,"Admin");
            Assert.Equal(HttpStatusCode.Unauthorized,(await anon.GetAsync(admin)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden,(await customer.GetAsync(admin)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden,(await customer.PutAsJsonAsync(admin+"/draft",new ThemeDraftRequest(null,new()))).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized,(await anon.PostAsJsonAsync(admin+"/publish",new ThemePublishRequest(null,"custom"))).StatusCode);
            var first = await Read<AdminStorefrontThemeDto>(await manager.GetAsync(admin));
            Assert.Null(first.Version); Assert.Equal("default",first.ActiveMode);
            Assert.Equal(StorefrontThemePalette.Tokens.Count,first.Tokens.Count);
            var before = await Read<PublicStorefrontThemeDto>(await anon.GetAsync(pub));
            Assert.Equal("default",before.Mode); Assert.Null(before.Version); Assert.Empty(before.Colors);
            Assert.Equal(HttpStatusCode.BadRequest,(await manager.PutAsJsonAsync(admin+"/draft",new ThemeDraftRequest(null,new(){[key]="url(https://evil.invalid)"}))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest,(await manager.PostAsJsonAsync(admin+"/publish",new ThemePublishRequest(null,"custom"))).StatusCode);

            // Race two initial saves with the same null version. Exactly one request wins.
            using var other = Client(app,"Admin");
            var race = await Task.WhenAll(manager.PutAsJsonAsync(admin+"/draft",new ThemeDraftRequest(null,new(){[key]="#112233"})),
                other.PutAsJsonAsync(admin+"/draft",new ThemeDraftRequest(null,new(){[key]="#445566"})));
            Assert.Single(race,r=>r.StatusCode==HttpStatusCode.OK);
            Assert.Single(race,r=>r.StatusCode==HttpStatusCode.Conflict);
            var initial = await Read<AdminStorefrontThemeDto>(race.Single(r=>r.StatusCode==HttpStatusCode.OK));
            var draft = await Read<AdminStorefrontThemeDto>(await manager.PutAsJsonAsync(admin+"/draft",new ThemeDraftRequest(initial.Version,new(){[key]="#abcdef"})));
            Assert.Equal("#ABCDEF",draft.DraftColors[key]); Assert.Empty(draft.PublishedColors);
            var stillDefault = await Read<PublicStorefrontThemeDto>(await anon.GetAsync(pub));
            Assert.Null(stillDefault.Version); Assert.Equal("default",stillDefault.Mode); Assert.Empty(stillDefault.Colors);
            Assert.Equal(HttpStatusCode.Conflict,(await other.PostAsJsonAsync(admin+"/publish",new ThemePublishRequest(initial.Version,"custom"))).StatusCode);
            var published = await Read<AdminStorefrontThemeDto>(await manager.PostAsJsonAsync(admin+"/publish",new ThemePublishRequest(draft.Version,"custom")));
            var active = await Read<PublicStorefrontThemeDto>(await anon.GetAsync(pub));
            Assert.Equal("custom",active.Mode); Assert.Equal("#ABCDEF",active.Colors[key]); Assert.Equal(published.PublishedVersion,active.Version);
            var later = await Read<AdminStorefrontThemeDto>(await manager.PutAsJsonAsync(admin+"/draft",new ThemeDraftRequest(published.Version,new(){[key]="#12345678"})));
            var unchanged = await Read<PublicStorefrontThemeDto>(await anon.GetAsync(pub));
            Assert.Equal(active.Version,unchanged.Version); Assert.Equal("#ABCDEF",unchanged.Colors[key]);
            var reset = await Read<AdminStorefrontThemeDto>(await manager.PostAsJsonAsync(admin+"/publish",new ThemePublishRequest(later.Version,"default")));
            Assert.Empty(reset.PublishedColors); Assert.Equal("#12345678",reset.DraftColors[key]);
            var restored = await Read<PublicStorefrontThemeDto>(await anon.GetAsync(pub));
            Assert.Empty(restored.Colors); Assert.Equal("default",restored.Mode);
            await app.StopAsync();
        }
        await using (var restarted = await Host())
        {
            using var manager = Client(restarted,"Admin"); using var anon=Client(restarted);
            var persisted = await Read<AdminStorefrontThemeDto>(await manager.GetAsync(admin));
            Assert.Equal("default",persisted.ActiveMode); Assert.Equal("#12345678",persisted.DraftColors[key]);
            await Read<AdminStorefrontThemeDto>(await manager.PostAsJsonAsync(admin+"/publish",new ThemePublishRequest(persisted.Version,"custom")));
            var active = await Read<PublicStorefrontThemeDto>(await anon.GetAsync(pub));
            Assert.Equal("custom",active.Mode); Assert.Equal("#12345678",active.Colors[key]);
            if (Environment.GetEnvironmentVariable("HVAC_THEME_CROSS_LAYER_ROOT") is { Length: > 0 } root)
            {
                var state = await Read<AdminStorefrontThemeDto>(await manager.GetAsync(admin));
                var blank = await Read<AdminStorefrontThemeDto>(await manager.PutAsJsonAsync(admin+"/draft",new ThemeDraftRequest(state.Version,new())));
                await Read<AdminStorefrontThemeDto>(await manager.PostAsJsonAsync(admin+"/publish",new ThemePublishRequest(blank.Version,"default")));
                var node = Environment.GetEnvironmentVariable("HVAC_THEME_NODE") ?? "node";
                var script = Path.Combine(root,"hvac-backend","ECommerce.Tests","Branding","theme-cross-layer.cjs");
                var psi = new System.Diagnostics.ProcessStartInfo(node) { UseShellExecute=false, RedirectStandardOutput=true, RedirectStandardError=true, CreateNoWindow=true };
                psi.ArgumentList.Add(script);
                psi.Environment["HVAC_THEME_FIXTURE_ORIGIN"] = anon.BaseAddress!.GetLeftPart(UriPartial.Authority);
                psi.Environment["HVAC_THEME_FIXTURE_JWT"] = Token("Admin");
                using var process = System.Diagnostics.Process.Start(psi)!;
                var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
                try { await process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromMinutes(4)).Token); }
                finally { if (!process.HasExited) process.Kill(entireProcessTree:true); }
                var log = await stdout + "\n" + await stderr;
                if (Environment.GetEnvironmentVariable("HVAC_THEME_CROSS_LAYER_LOG") is { Length: >0 } logPath)
                    await File.WriteAllTextAsync(logPath,log);
                Assert.True(process.ExitCode==0,log);
                Assert.Contains("THEME_REAL_PG_KESTREL_NEXT_PROXY_SSR_EDGE_DRAFT_CUSTOM_DEFAULT_REPUBLISH_PASS",log);
            }
            await restarted.StopAsync();
        }
    }
}
