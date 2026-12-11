using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace LANCommander.Amazon.Library;

/// <summary>
/// A game the account owns, as <c>GetEntitlements</c> returns it (and as nile stores it in
/// <c>library.json</c>). Only the fields the plugin uses are mapped.
/// </summary>
public sealed record Entitlement
{
    /// <summary>The entitlement id; <c>GetGameDownload</c> takes this.</summary>
    [JsonPropertyName("id")] public string Id { get; init; } = "";

    /// <summary><c>LIVE</c> for everything seen so far.</summary>
    [JsonPropertyName("state")] public string? State { get; init; }

    /// <summary>When the game was added to the account, as milliseconds since 1970, in a string.</summary>
    [JsonPropertyName("entitlementDateFromEpoch")] public string? EntitlementDateFromEpoch { get; init; }

    [JsonPropertyName("product")] public Product Product { get; init; } = new();

    /// <summary>When the game was added to the account, if the date could be read.</summary>
    [JsonIgnore]
    public DateTimeOffset? EntitledOn =>
        long.TryParse(EntitlementDateFromEpoch, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms)
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
            : null;
}

public sealed record Product
{
    /// <summary>Stable product id (<c>amzn1.adg.product.…</c>). The plugin's key for a game.</summary>
    [JsonPropertyName("id")] public string Id { get; init; } = "";

    [JsonPropertyName("title")] public string? Title { get; init; }
    [JsonPropertyName("sku")] public string? Sku { get; init; }
    [JsonPropertyName("description")] public string? Description { get; init; }

    /// <summary><c>Sonic:Game</c> for every game seen so far. DLC presumably differs.</summary>
    [JsonPropertyName("productLine")] public string? ProductLine { get; init; }

    [JsonPropertyName("productDetail")] public ProductDetail? ProductDetail { get; init; }

    [JsonIgnore] public ProductDetails? Details => ProductDetail?.Details;
}

public sealed record ProductDetail
{
    [JsonPropertyName("iconUrl")] public string? IconUrl { get; init; }
    [JsonPropertyName("details")] public ProductDetails? Details { get; init; }
}

public sealed partial record ProductDetails
{
    [JsonPropertyName("developer")] public string? Developer { get; init; }
    [JsonPropertyName("publisher")] public string? Publisher { get; init; }
    [JsonPropertyName("releaseDate")] public DateTimeOffset? ReleaseDate { get; init; }
    [JsonPropertyName("shortDescription")] public string? ShortDescription { get; init; }
    [JsonPropertyName("genres")] public IReadOnlyList<string> Genres { get; init; } = [];
    [JsonPropertyName("gameModes")] public IReadOnlyList<string> GameModes { get; init; } = [];
    [JsonPropertyName("logoUrl")] public string? LogoUrl { get; init; }
    [JsonPropertyName("backgroundUrl1")] public string? BackgroundUrl1 { get; init; }
    [JsonPropertyName("backgroundUrl2")] public string? BackgroundUrl2 { get; init; }
    [JsonPropertyName("pgCrownImageUrl")] public string? PrimeGamingImageUrl { get; init; }
    [JsonPropertyName("screenshots")] public IReadOnlyList<string> Screenshots { get; init; } = [];

    /// <summary>Links by site, keys in capitals (<c>STEAM</c>, <c>GOG</c>, <c>OFFICIAL</c>…). Missing ones are null.</summary>
    [JsonPropertyName("websites")] public IReadOnlyDictionary<string, string?> Websites { get; init; } =
        new Dictionary<string, string?>();

    /// <summary>A link by site name, compared without regard to case.</summary>
    public string? Website(string site) =>
        Websites.FirstOrDefault(pair => string.Equals(pair.Key, site, StringComparison.OrdinalIgnoreCase)).Value is { Length: > 0 } url
            ? url
            : null;

    /// <summary>The Steam app id, read from the Steam store link, or null.</summary>
    [JsonIgnore]
    public int? SteamAppId =>
        Website("STEAM") is { } url && SteamAppPattern().Match(url) is { Success: true } match
            ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)
            : null;

    [GeneratedRegex(@"store\.steampowered\.com/app/(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex SteamAppPattern();
}
