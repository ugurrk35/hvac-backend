using System.Text;
using SkiaSharp;

namespace ECommerce.API.Helper;

public static class ProductDocumentFile
{
    public const long MaximumFileSize = 10 * 1024 * 1024;
    public static string? SafeManufacturerUrl(string? input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > 2048 || input.Any(c => char.IsControl(c) || c == '\\')) return null;
        if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort ||
            !string.IsNullOrEmpty(uri.UserInfo) || uri.HostNameType != UriHostNameType.Dns ||
            !uri.IdnHost.Contains('.') || uri.IdnHost.EndsWith('.') || uri.IdnHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            uri.IdnHost.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) || uri.IsLoopback) return null;
        return uri.AbsoluteUri.Length <= 2048 ? uri.AbsoluteUri : null;
    }

    // Authenticate format independently of untrusted client MIME/extension. PDFs are always
    // served as attachment, never embedded. This is not an antivirus or full PDF parser.
    public static async Task<(byte[] Bytes, string Mime, string Extension)?> ReadAsync(IFormFile? file, CancellationToken cancellationToken)
    {
        if (file is null || file.Length <= 0 || file.Length > MaximumFileSize) return null;
        await using var input = file.OpenReadStream();
        using var output = new MemoryStream((int)file.Length);
        var buffer = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (output.Length + read > MaximumFileSize) return null;
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        var data = output.ToArray();
        var declared = file.ContentType.ToLowerInvariant();
        if (declared == "application/pdf" && data.Length >= 16)
        {
            var prefix = Encoding.ASCII.GetString(data, 0, 8);
            var tail = Encoding.ASCII.GetString(data, Math.Max(0, data.Length - 1024), Math.Min(1024, data.Length));
            if ((prefix.StartsWith("%PDF-1.") && prefix[7] >= '0' && prefix[7] <= '7' || prefix == "%PDF-2.0") && tail.TrimEnd().EndsWith("%%EOF"))
                return (data, declared, ".pdf");
        }
        if (declared is not ("image/jpeg" or "image/png" or "image/webp")) return null;
        try
        {
            using var codec = SKCodec.Create(new MemoryStream(data, writable: false));
            if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0 ||
                codec.Info.Width > 4096 || codec.Info.Height > 4096 || codec.FrameCount != 1) return null;
            var actual = codec.EncodedFormat switch {
                SKEncodedImageFormat.Jpeg => ("image/jpeg", ".jpg"),
                SKEncodedImageFormat.Png => ("image/png", ".png"),
                SKEncodedImageFormat.Webp => ("image/webp", ".webp"),
                _ => ("", "")
            };
            return actual.Item1 == declared ? (data, actual.Item1, actual.Item2) : null;
        }
        catch { return null; }
    }
    public static string ExtensionForMime(string mime) => mime switch { "application/pdf" => ".pdf", "image/jpeg" => ".jpg", "image/png" => ".png", "image/webp" => ".webp", _ => ".bin" };
}
