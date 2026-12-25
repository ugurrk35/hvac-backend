using SkiaSharp;

namespace ECommerce.API.Helper;

public static class SiteLogoFile
{
    public const int MaximumBytes = 5 * 1024 * 1024;
    private static readonly SemaphoreSlim DecodeSlots = new(2);

    // Only a decoded, bounded, single-frame raster is stored. Encoding anew strips metadata and trailing payloads.
    public static async Task<byte[]?> NormalizeAsync(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length <= 0 || file.Length > MaximumBytes) return null;
        var format = file.ContentType.ToLowerInvariant() switch
        {
            "image/png" => SKEncodedImageFormat.Png,
            "image/jpeg" => SKEncodedImageFormat.Jpeg,
            "image/webp" => SKEncodedImageFormat.Webp,
            _ => (SKEncodedImageFormat?)null
        };
        if (!format.HasValue) return null;
        await using var source = file.OpenReadStream();
        using var bytes = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while ((count = await source.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            if (bytes.Length + count > MaximumBytes) return null;
            await bytes.WriteAsync(buffer.AsMemory(0, count), ct);
        }
        await DecodeSlots.WaitAsync(ct);
        try
        {
            using var data = SKData.CreateCopy(bytes.ToArray());
            using var codec = SKCodec.Create(data);
            if (codec is null || codec.EncodedFormat != format.Value || codec.FrameCount > 1 ||
                codec.Info.Width is < 1 or > 2048 || codec.Info.Height is < 1 or > 2048) return null;
            var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888,
                codec.Info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul);
            using var bitmap = new SKBitmap(info);
            if (bitmap.GetPixels() == IntPtr.Zero || codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success) return null;
            var scale = Math.Min(1d, 1200d / Math.Max(info.Width, info.Height));
            using var resized = scale < 1 ? bitmap.Resize(new SKImageInfo(Math.Max(1, (int)(info.Width * scale)), Math.Max(1, (int)(info.Height * scale)), bitmap.ColorType, bitmap.AlphaType),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)) : null;
            if (scale < 1 && resized is null) return null;
            using var image = SKImage.FromBitmap(resized ?? bitmap);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            return png is not null && png.Size is > 0 and <= MaximumBytes ? png.ToArray() : null;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; }
        finally { DecodeSlots.Release(); }
    }
}
