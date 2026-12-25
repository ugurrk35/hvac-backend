using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;

namespace ECommerce.Service.Dtos.ProductDtos;

/// <summary>Only canonical 11-character YouTube video identifiers may be stored.</summary>
public static class YouTubeVideoLink
{
    private static readonly Regex VideoId = new(@"\A[A-Za-z0-9_-]{11}\z", RegexOptions.CultureInvariant);
    private static readonly Regex Watch = new(@"\Ahttps://(?:www\.|m\.)?youtube\.com/watch\?(?<query>[A-Za-z0-9_=&.%-]+)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Share = new(@"\Ahttps://youtu\.be/(?<id>[A-Za-z0-9_-]{11})(?:\?(?<query>[A-Za-z0-9_=&.%-]+))?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex QueryItem = new(@"\A[A-Za-z0-9_-]+=[A-Za-z0-9_.%-]*\z", RegexOptions.CultureInvariant);
    public static bool ValidId(string? value) => value is not null && VideoId.IsMatch(value);

    public static bool TryNormalize(string? url, out string? id)
    {
        id = null;
        if (url is null) return true;
        if (url.Length > 2048 || url.Any(c => char.IsControl(c) || c > 127)) return false;
        if (string.IsNullOrWhiteSpace(url)) return true;
        var input = url.Trim();
        var watch = Watch.Match(input);
        var share = Share.Match(input);
        if (!watch.Success && !share.Success) return false;
        // Path is case-sensitive despite DNS being case-insensitive.
        if (watch.Success && !input.Contains("/watch?", StringComparison.Ordinal)) return false;
        var rawQuery = (watch.Success ? watch : share).Groups["query"].Value;
        var entries = string.IsNullOrEmpty(rawQuery) ? Array.Empty<string>() : rawQuery.Split('&');
        if (entries.Any(entry => !QueryItem.IsMatch(entry))) return false;
        var videoParameters = entries.Where(entry => entry.StartsWith("v=", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (watch.Success)
        {
            if (videoParameters.Length != 1 || !videoParameters[0].StartsWith("v=", StringComparison.Ordinal) || !ValidId(videoParameters[0][2..])) return false;
            id = videoParameters[0][2..];
        }
        else
        {
            if (videoParameters.Length != 0 || !ValidId(share.Groups["id"].Value)) return false;
            id = share.Groups["id"].Value;
        }
        return true;
    }

    public static string? NormalizeOrThrow(string? value) =>
        TryNormalize(value, out var id) ? id : throw new ArgumentException("Only a valid HTTPS YouTube watch or youtu.be URL is allowed.");
}

[AttributeUsage(AttributeTargets.Property)]
public sealed class YouTubeVideoUrlAttribute : ValidationAttribute
{
    public YouTubeVideoUrlAttribute() : base("Geçerli HTTPS YouTube izleme veya youtu.be paylaşım bağlantısı kullanılmalıdır.") { }
    public override bool IsValid(object? value) => value is null || value is string url && YouTubeVideoLink.TryNormalize(url, out _);
}
