using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using StackExchange.Redis;

namespace ECommerce.API.Helper
{
    [AttributeUsage(AttributeTargets.Method)]
    public class CacheResponseAttribute : Attribute, IAsyncActionFilter
    {
        private readonly int _ttlSeconds;

        public CacheResponseAttribute(int ttlSeconds = 60)
        {
            _ttlSeconds = ttlSeconds;
        }

        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            var http = context.HttpContext;
            var services = http.RequestServices;
            var configuration = services.GetService<IConfiguration>();
            var logger = services.GetService<ILogger<CacheResponseAttribute>>();

            // ✅ Sadece GET istekleri cachelenir
            if (!HttpMethods.IsGet(http.Request.Method) || http.User.Identity?.IsAuthenticated == true || http.Request.Headers.ContainsKey("Authorization") || http.Request.Headers.ContainsKey("Cookie"))
            {
                await next();
                return;
            }

            // ⚙️ Redis cache feature flag
            var enabledSetting = configuration?["RedisCacheEnabled"];
            if (bool.TryParse(enabledSetting, out var isEnabled) && !isEnabled)
            {
                await next();
                return;
            }

            // ⚙️ Cache bypass header'ları kontrol et
            var noCacheHeader = http.Request.Headers["Cache-Control"].ToString()
                .Contains("no-cache", StringComparison.OrdinalIgnoreCase);
            var bypassHeader = http.Request.Headers["X-Bypass-Cache"].ToString()
                .Equals("true", StringComparison.OrdinalIgnoreCase);

            if (noCacheHeader || bypassHeader || http.Request.Headers["Cache-Control"].ToString().Contains("no-store", StringComparison.OrdinalIgnoreCase))
            {
                http.Response.Headers["X-Cache-Hit"] = "bypass";
                await next();
                return;
            }

            // 🔑 Cache key oluştur
            var path = http.Request.Path.ToString();
            var query = http.Request.QueryString.HasValue ? http.Request.QueryString.Value : string.Empty;
            var key = RedisCacheKeys.ApiResponse(configuration, path) + ":ok-json-v2:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(query ?? string.Empty)));

            string? cachedJson = null;
            IDatabase? db = null;

            try
            {
                var redis = services.GetRequiredService<IConnectionMultiplexer>();
                db = redis.GetDatabase();

                var cached = await db.StringGetAsync(key);
                if (cached.HasValue)
                {
                    cachedJson = cached.ToString();
                }
            }
            catch (Exception ex)
            {
                logger?.LogWarning("Redis GET failed: {ErrorType}", ex.GetType().Name);
            }

            // ✅ Cache'de varsa direkt dön
            if (!string.IsNullOrEmpty(cachedJson))
            {
                http.Response.Headers["X-Cache-Hit"] = "true";

                context.Result = new ContentResult
                {
                    Content = cachedJson,
                    ContentType = "application/json",
                    StatusCode = 200
                };
                return;
            }

            // ⏩ Cache yoksa API normal çalışsın
            var executed = await next();

            try
            {
                if (db != null && executed.Exception == null && executed.Result is ObjectResult objectResult && (objectResult.StatusCode ?? http.Response.StatusCode) == 200 && objectResult.Value != null && objectResult.Value is not string)
                {
                    var options = services.GetService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Mvc.JsonOptions>>()?.Value.JsonSerializerOptions
                        ?? new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
                    var json = System.Text.Json.JsonSerializer.Serialize(objectResult.Value, objectResult.Value.GetType(), options);

                    await db.StringSetAsync(key, json, TimeSpan.FromSeconds(_ttlSeconds));
                    http.Response.Headers["X-Cache-Hit"] = "false";
                }
            }
            catch (Exception ex)
            {
                logger?.LogWarning("Redis SET failed: {ErrorType}", ex.GetType().Name);
            }
        }
    }
}
