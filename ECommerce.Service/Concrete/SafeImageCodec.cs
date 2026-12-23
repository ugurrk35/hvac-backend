using SkiaSharp;

namespace ECommerce.Service.Concrete;

internal static class SafeImageCodec
{
    internal const long MaxUploadBytes = 5 * 1024 * 1024;
    internal const long MaxStoredBytes = 20 * 1024 * 1024;
    internal const long MaxPixels = 24_000_000;
    private const int MaxDimension = 12000;

    internal static SKEncodedImageFormat FormatForExtension(string extension) => extension.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => SKEncodedImageFormat.Jpeg,
        ".png" => SKEncodedImageFormat.Png,
        ".webp" => SKEncodedImageFormat.Webp,
        _ => throw new ArgumentException("Unsupported image extension")
    };

    internal static string ExtensionForFormat(SKEncodedImageFormat format) => format switch
    {
        SKEncodedImageFormat.Jpeg => ".jpg",
        SKEncodedImageFormat.Png => ".png",
        SKEncodedImageFormat.Webp => ".webp",
        _ => throw new ArgumentException("Unsupported image content")
    };

    internal static void ValidateDimensions(int width, int height)
    {
        if (width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension || (long)width * height > MaxPixels)
            throw new ArgumentException("Image dimensions are not allowed");
    }

    internal static async Task<byte[]> ReadBoundedAsync(Stream source, long maxBytes)
    {
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while ((count = await source.ReadAsync(buffer.AsMemory())) > 0)
        {
            if (output.Length + count > maxBytes) throw new ArgumentException("Image file exceeds size limit");
            await output.WriteAsync(buffer.AsMemory(0, count));
        }
        if (output.Length == 0) throw new ArgumentException("Image is empty");
        return output.ToArray();
    }

    internal static SKBitmap Decode(byte[] bytes, SKEncodedImageFormat? requiredFormat, out SKEncodedImageFormat detectedFormat)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data) ?? throw new ArgumentException("Invalid image content");
        detectedFormat = codec.EncodedFormat;
        _ = ExtensionForFormat(detectedFormat); // Reject unsupported codecs before allocating pixels.
        if (requiredFormat.HasValue && requiredFormat.Value != detectedFormat)
            throw new ArgumentException("Image content does not match its file extension");

        ValidateDimensions(codec.Info.Width, codec.Info.Height);
        if (codec.FrameCount > 1)
            throw new ArgumentException("Animated images are not supported");

        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888,
            codec.Info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul);
        var bitmap = new SKBitmap(info);
        try
        {
            if (bitmap.GetPixels() == IntPtr.Zero || codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success)
                throw new ArgumentException("Invalid or incomplete image content");
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    internal static SKBitmap Resize(SKBitmap bitmap, int width, int height)
    {
        ValidateDimensions(width, height);
        return bitmap.Resize(new SKImageInfo(width, height, bitmap.ColorType, bitmap.AlphaType),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
            ?? throw new ArgumentException("Image resize failed");
    }

    internal static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format, int quality)
    {
        _ = ExtensionForFormat(format);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(format, quality) ?? throw new ArgumentException("Image encoding failed");
        if (encoded.Size <= 0 || encoded.Size > MaxStoredBytes)
            throw new ArgumentException("Encoded image exceeds size limit");
        return encoded.ToArray();
    }
}
