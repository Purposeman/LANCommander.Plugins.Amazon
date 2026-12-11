using System.Text.Json;
using System.Text.Json.Serialization;

namespace LANCommander.Amazon.Library;

/// <summary>One page of <c>GetEntitlements</c>.</summary>
/// <param name="Entitlements">The games on this page.</param>
/// <param name="NextToken">Pass back to get the next page; null on the last page.</param>
public sealed record EntitlementsPage(
    [property: JsonPropertyName("entitlements")] IReadOnlyList<Entitlement> Entitlements,
    [property: JsonPropertyName("nextToken")] string? NextToken);

/// <summary>Reads entitlements from the API's pages, or from nile's <c>library.json</c>.</summary>
public static class EntitlementReader
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Reads one <c>GetEntitlements</c> response.</summary>
    public static EntitlementsPage ReadPage(string json) =>
        JsonSerializer.Deserialize<EntitlementsPage>(json, Options) is { } page
            ? page with { Entitlements = page.Entitlements ?? [] }
            : new EntitlementsPage([], null);

    /// <summary>Reads nile's <c>library.json</c>: a plain list of entitlements.</summary>
    public static IReadOnlyList<Entitlement> ReadList(string json) =>
        JsonSerializer.Deserialize<List<Entitlement>>(json, Options) ?? [];

    /// <summary>
    /// The games to show: one per product (the API can list a product more than once), only
    /// <c>LIVE</c> ones, ordered by title.
    /// </summary>
    public static IReadOnlyList<Entitlement> Games(IEnumerable<Entitlement> entitlements) =>
        entitlements
            .Where(entitlement => entitlement.Product.Id.Length > 0)
            .Where(entitlement => entitlement.State is null
                || string.Equals(entitlement.State, "LIVE", StringComparison.OrdinalIgnoreCase))
            .DistinctBy(entitlement => entitlement.Product.Id)
            .OrderBy(entitlement => entitlement.Product.Title ?? entitlement.Product.Id, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
}
