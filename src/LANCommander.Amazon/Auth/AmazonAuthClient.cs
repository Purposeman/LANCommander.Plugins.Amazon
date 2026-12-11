using System.Text.Json;
using System.Text.Json.Nodes;
using LANCommander.Amazon.Api;

namespace LANCommander.Amazon.Auth;

/// <summary>
/// Links an account the way the Amazon Games app does: the code from the sign-in page registers a
/// "device", which gets a refresh token. Each linked account shows up as a device on the Amazon account.
/// </summary>
public sealed class AmazonAuthClient(HttpClient http, TimeProvider? time = null)
{
    public const string ApiBase = "https://api.amazon.com";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Registers the device for a finished sign-in.</summary>
    /// <param name="login">The sign-in that produced the code.</param>
    /// <param name="code">The authorization code (see <see cref="AmazonLogin.ParseCode"/>).</param>
    public async Task<AmazonCredentials> RegisterAsync(AmazonLogin login, string code, CancellationToken cancellationToken = default)
    {
        var body = new JsonObject
        {
            ["auth_data"] = new JsonObject
            {
                ["authorization_code"] = code,
                ["client_domain"] = "DeviceLegacy",
                ["client_id"] = login.ClientId,
                ["code_algorithm"] = "SHA-256",
                ["code_verifier"] = login.CodeVerifier,
                ["use_global_authentication"] = false,
            },
            ["registration_data"] = new JsonObject
            {
                ["app_name"] = AmazonHttp.AppName,
                ["app_version"] = AmazonHttp.AppVersion,
                ["device_model"] = "Windows",
                ["device_name"] = null,
                ["device_serial"] = login.Serial,
                ["device_type"] = AmazonLogin.DeviceType,
                ["domain"] = "Device",
                ["os_version"] = "10.0.19044.0",
            },
            ["requested_extensions"] = new JsonArray("customer_info", "device_info"),
            ["requested_token_type"] = new JsonArray("bearer", "mac_dms"),
            ["user_context_map"] = new JsonObject(),
        };

        var now = _time.GetUtcNow();
        var answer = await AmazonHttp.SendAsync(http, AmazonHttp.Post($"{ApiBase}/auth/register", body), "Linking the account", cancellationToken);
        var success = answer["response"]?["success"];

        const string what = "Linking the account";

        return new AmazonCredentials(
            UserId: AmazonHttp.RequiredString(success, what, "extensions", "customer_info", "user_id"),
            Name: success?["extensions"]?["customer_info"]?["given_name"]?.GetValue<string>(),
            DeviceSerial: success?["extensions"]?["device_info"]?["device_serial_number"]?.GetValue<string>() is { Length: > 0 } serial
                ? serial
                : login.Serial,
            AccessToken: AmazonHttp.RequiredString(success, what, "tokens", "bearer", "access_token"),
            RefreshToken: AmazonHttp.RequiredString(success, what, "tokens", "bearer", "refresh_token"),
            ExpiresOn: now + ExpiresIn(success?["tokens"]?["bearer"]?["expires_in"]));
    }

    /// <summary>Gets a new access token. The refresh token stays the same.</summary>
    public async Task<AmazonCredentials> RefreshAsync(AmazonCredentials credentials, CancellationToken cancellationToken = default)
    {
        var body = new JsonObject
        {
            ["source_token"] = credentials.RefreshToken,
            ["source_token_type"] = "refresh_token",
            ["requested_token_type"] = "access_token",
            ["app_name"] = AmazonHttp.AppName,
            ["app_version"] = AmazonHttp.AppVersion,
        };

        var now = _time.GetUtcNow();
        var answer = await AmazonHttp.SendAsync(http, AmazonHttp.Post($"{ApiBase}/auth/token", body), "Refreshing the sign-in", cancellationToken);

        return credentials with
        {
            AccessToken = AmazonHttp.RequiredString(answer, "Refreshing the sign-in", "access_token"),
            ExpiresOn = now + ExpiresIn(answer["expires_in"]),
        };
    }

    /// <summary>The access token, refreshed first if it is about to expire.</summary>
    public async Task<AmazonCredentials> EnsureFreshAsync(AmazonCredentials credentials, CancellationToken cancellationToken = default) =>
        credentials.IsExpired(_time.GetUtcNow())
            ? await RefreshAsync(credentials, cancellationToken)
            : credentials;

    /// <summary>Removes the device from the Amazon account. The tokens stop working.</summary>
    public async Task DeregisterAsync(AmazonCredentials credentials, CancellationToken cancellationToken = default)
    {
        var body = new JsonObject
        {
            ["request_metadata"] = new JsonObject
            {
                ["app_name"] = AmazonHttp.AppName,
                ["app_version"] = AmazonHttp.AppVersion,
            },
        };

        var request = AmazonHttp.Post($"{ApiBase}/auth/deregister", body);
        request.Headers.TryAddWithoutValidation("Authorization", $"bearer {credentials.AccessToken}");

        await AmazonHttp.SendAsync(http, request, "Unlinking the account", cancellationToken);
    }

    // expires_in comes as a number or a string of seconds; an hour if missing.
    private static TimeSpan ExpiresIn(JsonNode? node)
    {
        var seconds = node?.GetValueKind() switch
        {
            JsonValueKind.Number => node.GetValue<double>(),
            JsonValueKind.String when double.TryParse(node.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => 3600,
        };

        return TimeSpan.FromSeconds(seconds);
    }
}
