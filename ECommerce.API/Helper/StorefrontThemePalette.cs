using System.Text.Json;
using System.Text.RegularExpressions;

namespace ECommerce.API.Helper;

public sealed record ThemeToken(string Key, string Label, string Group, string DefaultValue);

public static partial class StorefrontThemePalette
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    [GeneratedRegex(@"\A#[0-9a-fA-F]{6}([0-9a-fA-F]{2})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex HexColor();
    [GeneratedRegex(@"\Atheme-[a-z0-9]+(?:-[a-z0-9]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex KeyFormat();
    public static IReadOnlyList<ThemeToken> Tokens { get; } = Load();
    private static readonly HashSet<string> Allowed = Tokens.Select(t => t.Key).ToHashSet(StringComparer.Ordinal);

    private static IReadOnlyList<ThemeToken> Load()
    {
        using var stream = typeof(StorefrontThemePalette).Assembly.GetManifestResourceStream("ECommerce.API.ThemeTokens.json")
            ?? throw new InvalidOperationException("Theme token catalog missing.");
        var tokens = JsonSerializer.Deserialize<ThemeToken[]>(stream, Json) ?? throw new InvalidOperationException("Invalid theme token catalog.");
        if (tokens.Length == 0 || tokens.Any(t => string.IsNullOrWhiteSpace(t.Key) || !KeyFormat().IsMatch(t.Key) ||
            string.IsNullOrWhiteSpace(t.Label) || string.IsNullOrWhiteSpace(t.Group) ||
            t.DefaultValue is null || !HexColor().IsMatch(t.DefaultValue)) ||
            tokens.Select(t => t.Key).Distinct(StringComparer.Ordinal).Count() != tokens.Length)
            throw new InvalidOperationException("Invalid or duplicate theme tokens.");
        return Array.AsReadOnly(tokens);
    }

    public static bool TryNormalize(IReadOnlyDictionary<string, string>? colors, out Dictionary<string, string> normalized)
    {
        normalized = new(StringComparer.Ordinal);
        if (colors is null || colors.Count > Allowed.Count) return false;
        foreach (var item in colors)
        {
            if (!Allowed.Contains(item.Key) || item.Value is null || !HexColor().IsMatch(item.Value))
            { normalized.Clear(); return false; }
            normalized.Add(item.Key, item.Value.ToUpperInvariant());
        }
        return true;
    }

    // A catalog change or malformed persisted JSON must not emit untrusted CSS to the storefront.
    public static Dictionary<string, string> ReadStored(string? stored)
    {
        try
        {
            var data = JsonSerializer.Deserialize<Dictionary<string, string>>(stored ?? "{}", Json);
            return TryNormalize(data, out var safe) ? safe : new();
        }
        catch (JsonException) { return new(); }
    }

    public static string Serialize(Dictionary<string, string> safe) => JsonSerializer.Serialize(safe, Json);
}
