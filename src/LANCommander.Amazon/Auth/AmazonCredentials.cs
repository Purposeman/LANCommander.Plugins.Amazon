namespace LANCommander.Amazon.Auth;

/// <summary>
/// A linked account: its tokens and the registered device. Store it as a secret; the refresh
/// token gives access to the account until the device is deregistered.
/// </summary>
/// <param name="UserId">Amazon's customer id (<c>amzn1.account.…</c>).</param>
/// <param name="Name">The account holder's first name, for display.</param>
/// <param name="DeviceSerial">The registered device's serial. Its SHA-256 is the library's hardware hash.</param>
/// <param name="AccessToken">Bearer access token, valid about an hour.</param>
/// <param name="RefreshToken">Long-lived refresh token.</param>
/// <param name="ExpiresOn">When <paramref name="AccessToken"/> stops working.</param>
public sealed record AmazonCredentials(
    string UserId,
    string? Name,
    string DeviceSerial,
    string AccessToken,
    string RefreshToken,
    DateTimeOffset ExpiresOn)
{
    /// <summary>The access token has expired, or will within <paramref name="margin"/> (default 5 minutes).</summary>
    public bool IsExpired(DateTimeOffset now, TimeSpan? margin = null) =>
        now >= ExpiresOn - (margin ?? TimeSpan.FromMinutes(5));
}
