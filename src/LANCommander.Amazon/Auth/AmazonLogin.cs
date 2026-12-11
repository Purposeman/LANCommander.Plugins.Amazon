using System.Security.Cryptography;
using System.Text;
using System.Web;

namespace LANCommander.Amazon.Auth;

/// <summary>
/// A sign-in in progress. Everything here must be kept until the person pastes back the address
/// Amazon sends them to: the code in it only works with this verifier, serial and client id.
/// </summary>
/// <param name="Url">The sign-in page to open.</param>
/// <param name="ClientId">Hex of <c>{Serial}#A2UMVHOX7UP4V7</c>.</param>
/// <param name="CodeVerifier">The PKCE verifier the URL's challenge was made from.</param>
/// <param name="Serial">The "device" serial this sign-in registers.</param>
/// <param name="CreatedOn">When the sign-in was started, to expire stale ones.</param>
public sealed record AmazonLogin(string Url, string ClientId, string CodeVerifier, string Serial, DateTimeOffset CreatedOn)
{
    /// <summary>Amazon's device type for the Amazon Games app on Windows.</summary>
    public const string DeviceType = "A2UMVHOX7UP4V7";

    private const string MarketplaceId = "ATVPDKIKX0DER";
    private const string CodeParameter = "openid.oa2.authorization_code";

    /// <summary>Starts a sign-in: a new serial, client id and PKCE pair, and the page to open.</summary>
    public static AmazonLogin Create(TimeProvider? time = null)
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var serial = Guid.NewGuid().ToString("N").ToUpperInvariant();
        var clientId = Convert.ToHexStringLower(Encoding.ASCII.GetBytes($"{serial}#{DeviceType}"));

        var query = new (string Name, string Value)[]
        {
            ("openid.ns", "http://specs.openid.net/auth/2.0"),
            ("openid.claimed_id", "http://specs.openid.net/auth/2.0/identifier_select"),
            ("openid.identity", "http://specs.openid.net/auth/2.0/identifier_select"),
            ("openid.mode", "checkid_setup"),
            ("openid.oa2.scope", "device_auth_access"),
            ("openid.ns.oa2", "http://www.amazon.com/ap/ext/oauth/2"),
            ("openid.oa2.response_type", "code"),
            ("openid.oa2.code_challenge_method", "S256"),
            ("openid.oa2.client_id", $"device:{clientId}"),
            ("language", "en_US"),
            ("marketPlaceId", MarketplaceId),
            ("openid.return_to", "https://www.amazon.com"),
            ("openid.pape.max_auth_age", "0"),
            ("openid.assoc_handle", "amzn_sonic_games_launcher"),
            ("pageId", "amzn_sonic_games_launcher"),
            ("openid.oa2.code_challenge", challenge),
        };

        var url = "https://amazon.com/ap/signin?" + string.Join('&',
            query.Select(pair => $"{Uri.EscapeDataString(pair.Name)}={Uri.EscapeDataString(pair.Value)}"));

        return new AmazonLogin(url, clientId, verifier, serial, (time ?? TimeProvider.System).GetUtcNow());
    }

    /// <summary>
    /// The authorization code from what the person pasted: the whole amazon.com address they ended
    /// up on, or just the code. Null if there is no code in it.
    /// </summary>
    public static string? ParseCode(string? pasted)
    {
        var text = pasted?.Trim();

        if (string.IsNullOrEmpty(text))
            return null;

        if (Uri.TryCreate(text, UriKind.Absolute, out var uri))
        {
            var code = HttpUtility.ParseQueryString(uri.Query)[CodeParameter];

            return string.IsNullOrWhiteSpace(code) ? null : code;
        }

        // A bare code: no spaces, no URL characters.
        return text.Any(c => char.IsWhiteSpace(c) || c is '/' or '?' or '&' or '=') ? null : text;
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
