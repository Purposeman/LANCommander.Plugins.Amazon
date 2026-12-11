using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LANCommander.Amazon.Auth;
using LANCommander.Amazon.Library;
using LANCommander.Amazon.Manifests;

namespace LANCommander.Amazon.Api;

/// <summary>Where a game's files can be downloaded, for its current version.</summary>
/// <param name="DownloadUrl">Base address; the manifest and files are under it.</param>
/// <param name="VersionId">The version the address serves.</param>
public sealed record GameDownload(string DownloadUrl, string VersionId)
{
    /// <summary>Address of <c>manifest.proto</c>.</summary>
    public Uri ManifestUrl => Under("manifest.proto");

    /// <summary>Address of a file, by its SHA-256 from the manifest.</summary>
    public Uri FileUrl(string sha256) => Under($"files/{sha256}");

    // The name goes on the path; the query string (a signature) stays as it is.
    private Uri Under(string name)
    {
        var builder = new UriBuilder(DownloadUrl);
        builder.Path = builder.Path.TrimEnd('/') + "/" + name;
        return builder.Uri;
    }
}

/// <summary>The library and download endpoints the Amazon Games app uses.</summary>
public sealed class AmazonDistributionClient(HttpClient http)
{
    /// <summary>Tests serve manifests they made themselves, which Amazon hasn't signed.</summary>
    internal bool VerifyManifestSignature { get; init; } = true;

    public const string EntitlementsUrl = "https://gaming.amazon.com/api/distribution/entitlements";
    public const string DistributionUrl = "https://gaming.amazon.com/api/distribution/v2/public";

    private const string EntitlementsTarget = "com.amazon.animusdistributionservice.entitlement.AnimusEntitlementsService.GetEntitlements";
    private const string DistributionService = "com.amazon.animusdistributionservice.external.AnimusDistributionService";

    // The Amazon Games app's key id for GetEntitlements; constant.
    private const string KeyId = "d5dc8b8b-86c8-4fc4-ae93-18c0def5314d";

    /// <summary>Every game the account owns, one per product, ordered by title.</summary>
    public async Task<IReadOnlyList<Entitlement>> GetEntitlementsAsync(AmazonCredentials credentials, CancellationToken cancellationToken = default)
    {
        var all = new List<Entitlement>();
        var hardwareHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(credentials.DeviceSerial)));
        string? nextToken = null;
        var seenTokens = new HashSet<string>();

        do
        {
            var body = new JsonObject
            {
                ["Operation"] = "GetEntitlements",
                ["clientId"] = "Sonic",
                ["syncPoint"] = null,
                ["nextToken"] = nextToken,
                ["maxResults"] = 50,
                ["productIdFilter"] = null,
                ["keyId"] = KeyId,
                ["hardwareHash"] = hardwareHash,
            };

            var answer = await SendAsync(EntitlementsUrl, EntitlementsTarget, credentials, body, "Reading the library", cancellationToken);
            var page = answer.Deserialize<EntitlementsPage>(EntitlementReader.Options)
                ?? throw new AmazonApiException("Reading the library: the answer could not be read.");

            all.AddRange(page.Entitlements ?? []);
            nextToken = page.NextToken;

            // Guard against a token that never changes.
            if (nextToken is not null && !seenTokens.Add(nextToken))
                throw new AmazonApiException("Reading the library: Amazon returned the same page token twice.");
        }
        while (!string.IsNullOrEmpty(nextToken));

        return EntitlementReader.Games(all);
    }

    /// <summary>Where to download a game's current version.</summary>
    /// <param name="entitlementId">The entitlement's <see cref="Entitlement.Id"/>, not the product id.</param>
    public async Task<GameDownload> GetGameDownloadAsync(AmazonCredentials credentials, string entitlementId, CancellationToken cancellationToken = default)
    {
        const string what = "Getting the download";

        var body = new JsonObject
        {
            ["entitlementId"] = entitlementId,
            ["Operation"] = "GetGameDownload",
        };

        var answer = await SendAsync(DistributionUrl, $"{DistributionService}.GetGameDownload", credentials, body, what, cancellationToken);

        return new GameDownload(
            AmazonHttp.RequiredString(answer, what, "downloadUrl"),
            AmazonHttp.RequiredString(answer, what, "versionId"));
    }

    /// <summary>The current version of each product, by product id. Products Amazon doesn't know are left out.</summary>
    public async Task<IReadOnlyDictionary<string, string>> GetLiveVersionIdsAsync(
        AmazonCredentials credentials, IEnumerable<string> productIds, CancellationToken cancellationToken = default)
    {
        var ids = productIds.Distinct().ToList();
        var versions = new Dictionary<string, string>();

        // Asked in batches, to keep requests small.
        foreach (var batch in ids.Chunk(100))
        {
            var body = new JsonObject
            {
                ["adgProductIds"] = new JsonArray(batch.Select(id => (JsonNode)JsonValue.Create(id)).ToArray()),
                ["Operation"] = "GetLiveVersions",
            };

            var answer = await SendAsync(DistributionUrl, $"{DistributionService}.GetLiveVersionIds", credentials, body, "Checking for updates", cancellationToken);

            if (answer["adgProductIdToVersionIdMap"] is JsonObject map)
            {
                foreach (var (productId, version) in map)
                {
                    if (version?.GetValueKind() == JsonValueKind.String)
                        versions[productId] = version.GetValue<string>();
                }
            }
        }

        return versions;
    }

    /// <summary>Downloads and checks a game's manifest.</summary>
    public async Task<AmazonManifest> GetManifestAsync(GameDownload download, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, download.ManifestUrl);
        request.Headers.TryAddWithoutValidation("User-Agent", AmazonHttp.UserAgent);

        using var response = await http.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw new AmazonApiException($"Downloading the manifest: Amazon answered {(int)response.StatusCode} {response.ReasonPhrase}.", response.StatusCode);

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);

        return AmazonManifestReader.Read(bytes, VerifyManifestSignature);
    }

    private Task<JsonNode> SendAsync(string url, string target, AmazonCredentials credentials, JsonNode body, string what, CancellationToken cancellationToken)
    {
        var request = AmazonHttp.Post(url, body);

        request.Headers.TryAddWithoutValidation("X-Amz-Target", target);
        request.Headers.TryAddWithoutValidation("x-amzn-token", credentials.AccessToken);
        request.Headers.TryAddWithoutValidation("UserAgent", "com.amazon.agslauncher.win/3.0.9202.1");
        request.Content!.Headers.TryAddWithoutValidation("Content-Encoding", "amz-1.0");

        return AmazonHttp.SendAsync(http, request, what, cancellationToken);
    }
}
