using AngleSharp.Html.Parser;
using Ganss.Xss;
using System.Text.RegularExpressions;

namespace ECommerce.API.Helper;

/// <summary>Canonical, first-party raster media only; never interpret user-supplied origins.</summary>
public static class CmsContentSanitizer
{
    private const string MediaOrigin = "https://api.kombiklimaburada.com";
    private static readonly Regex MediaPath = new(@"^/(?:api/)?uploads/images/[a-zA-Z0-9_-]{1,150}\.(?:jpeg|jpg|png|webp)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string? SafeImageUrl(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return null;
        var value = source.Trim();
        // The raw path must match before parsing; reject queries, fragments,
        // dot segments, encoded separators, backslashes, userinfo and alternate hosts.
        if (value.StartsWith(MediaOrigin + "/", StringComparison.OrdinalIgnoreCase))
            value = value[MediaOrigin.Length..];
        if (!MediaPath.IsMatch(value)) return null;
        return MediaOrigin + (value.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) ? value[4..] : value);
    }

    public static string Sanitize(string? html)
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedTags.Clear();
        sanitizer.AllowedTags.UnionWith(["a", "b", "blockquote", "br", "code", "details", "div", "em", "h1", "h2", "h3", "h4", "h5", "h6", "hr", "i", "img", "li", "ol", "p", "pre", "s", "span", "strong", "summary", "u", "ul"]);
        sanitizer.AllowedAttributes.Clear();
        sanitizer.AllowedAttributes.UnionWith(["href", "target", "rel", "src", "alt", "width", "height", "title"]);
        sanitizer.AllowedSchemes.Clear();
        sanitizer.AllowedSchemes.UnionWith(["http", "https", "mailto"]);
        var doc = new HtmlParser().ParseDocument(sanitizer.Sanitize(html ?? string.Empty));
        foreach (var image in doc.QuerySelectorAll("img"))
        {
            var source = SafeImageUrl(image.GetAttribute("src"));
            if (source is null) { image.Remove(); continue; }
            image.SetAttribute("src", source);
            foreach (var attr in new[] { "width", "height" })
            {
                if (image.HasAttribute(attr) && (!int.TryParse(image.GetAttribute(attr), out var value) || value < 1 || value > 4096))
                    image.RemoveAttribute(attr);
            }
        }
        foreach (var element in doc.QuerySelectorAll("[src]:not(img),[width]:not(img),[height]:not(img)"))
            foreach (var attr in new[] { "src", "width", "height" }) element.RemoveAttribute(attr);
        foreach (var link in doc.QuerySelectorAll("a[target]"))
            if (string.Equals(link.GetAttribute("target"), "_blank", StringComparison.OrdinalIgnoreCase))
                link.SetAttribute("rel", "noopener noreferrer");
        return doc.Body?.InnerHtml ?? string.Empty;
    }
}
