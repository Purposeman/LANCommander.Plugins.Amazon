using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web;
using LANCommander.Amazon.Api;
using LANCommander.Amazon.Auth;

namespace LANCommander.Amazon.Tests;

public class AuthTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Login_url_carries_a_matching_challenge_and_client_id()
    {
        var login = AmazonLogin.Create();
        var uri = new Uri(login.Url);
        var query = HttpUtility.ParseQueryString(uri.Query);

        Assert.Equal("amazon.com", uri.Host);
        Assert.Equal("/ap/signin", uri.AbsolutePath);
        Assert.Equal($"device:{login.ClientId}", query["openid.oa2.client_id"]);
        Assert.Equal("S256", query["openid.oa2.code_challenge_method"]);
        Assert.Equal("amzn_sonic_games_launcher", query["openid.assoc_handle"]);
        Assert.Equal("https://www.amazon.com", query["openid.return_to"]);

        var expectedChallenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(login.CodeVerifier)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(expectedChallenge, query["openid.oa2.code_challenge"]);

        Assert.Matches("^[0-9A-F]{32}$", login.Serial);
        Assert.Equal($"{login.Serial}#A2UMVHOX7UP4V7", Encoding.ASCII.GetString(Convert.FromHexString(login.ClientId)));
        Assert.Matches("^[A-Za-z0-9_-]{43}$", login.CodeVerifier);
    }

    [Theory]
    [InlineData("https://www.amazon.com/?openid.assoc_handle=amzn_sonic&openid.oa2.authorization_code=ANcodeXyz&openid.mode=id_res", "ANcodeXyz")]
    [InlineData("  ANcodeXyz  ", "ANcodeXyz")]
    [InlineData("https://www.amazon.com/?openid.mode=cancel", null)]
    [InlineData("", null)]
    [InlineData("not a code", null)]
    public void Finds_the_code_in_what_was_pasted(string pasted, string? expected) =>
        Assert.Equal(expected, AmazonLogin.ParseCode(pasted));

    [Fact]
    public async Task Register_sends_what_nile_sends_and_reads_the_answer()
    {
        var login = AmazonLogin.Create();
        var fake = new FakeHttp(_ => FakeHttp.Json("""
            { "response": { "success": {
                "tokens": { "bearer": { "access_token": "Atna|access", "refresh_token": "Atnr|refresh", "expires_in": "3600" } },
                "extensions": {
                  "customer_info": { "user_id": "amzn1.account.ME", "given_name": "Kaktus" },
                  "device_info": { "device_serial_number": "SERIAL-FROM-AMAZON" } } } } }
            """));

        var credentials = await new AmazonAuthClient(fake.Client(), new FixedTime(Now)).RegisterAsync(login, "CODE");

        var sent = Assert.Single(fake.Sent);
        Assert.Equal("https://api.amazon.com/auth/register", sent.Uri.ToString());
        Assert.Equal("AGSLauncher/1.0.0", sent.Header("User-Agent"));
        Assert.Equal("CODE", (string?)sent.Json["auth_data"]!["authorization_code"]);
        Assert.Equal(login.ClientId, (string?)sent.Json["auth_data"]!["client_id"]);
        Assert.Equal(login.CodeVerifier, (string?)sent.Json["auth_data"]!["code_verifier"]);
        Assert.Equal(login.Serial, (string?)sent.Json["registration_data"]!["device_serial"]);
        Assert.Equal("A2UMVHOX7UP4V7", (string?)sent.Json["registration_data"]!["device_type"]);

        Assert.Equal("amzn1.account.ME", credentials.UserId);
        Assert.Equal("Kaktus", credentials.Name);
        Assert.Equal("SERIAL-FROM-AMAZON", credentials.DeviceSerial);
        Assert.Equal("Atna|access", credentials.AccessToken);
        Assert.Equal("Atnr|refresh", credentials.RefreshToken);
        Assert.Equal(Now.AddHours(1), credentials.ExpiresOn);
    }

    [Fact]
    public async Task Register_reports_a_refused_code()
    {
        var fake = new FakeHttp(_ => FakeHttp.Json("""{ "response": { "error": { "code": "InvalidValue" } } }""", HttpStatusCode.BadRequest));

        var error = await Assert.ThrowsAsync<AmazonApiException>(() =>
            new AmazonAuthClient(fake.Client()).RegisterAsync(AmazonLogin.Create(), "OLD"));

        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Contains("InvalidValue", error.Body);
    }

    [Fact]
    public async Task Refreshes_only_when_about_to_expire()
    {
        var time = new FixedTime(Now);
        var fake = new FakeHttp(_ => FakeHttp.Json("""{ "access_token": "Atna|new", "expires_in": 3600, "token_type": "bearer" }"""));
        var auth = new AmazonAuthClient(fake.Client(), time);
        var credentials = new AmazonCredentials("u", null, "S", "Atna|old", "Atnr|refresh", Now.AddMinutes(30));

        Assert.Same(credentials, await auth.EnsureFreshAsync(credentials));
        Assert.Empty(fake.Sent);

        time.Now = Now.AddMinutes(27);
        var fresh = await auth.EnsureFreshAsync(credentials);

        var sent = Assert.Single(fake.Sent);
        Assert.Equal("https://api.amazon.com/auth/token", sent.Uri.ToString());
        Assert.Equal("Atnr|refresh", (string?)sent.Json["source_token"]);
        Assert.Equal("refresh_token", (string?)sent.Json["source_token_type"]);
        Assert.Equal("Atna|new", fresh.AccessToken);
        Assert.Equal("Atnr|refresh", fresh.RefreshToken);
        Assert.Equal(Now.AddMinutes(87), fresh.ExpiresOn);
    }

    [Fact]
    public async Task Deregister_signs_with_the_access_token()
    {
        var fake = new FakeHttp(_ => FakeHttp.Json("""{ "response": { "success": {} } }"""));
        var credentials = new AmazonCredentials("u", null, "S", "Atna|token", "r", Now);

        await new AmazonAuthClient(fake.Client()).DeregisterAsync(credentials);

        var sent = Assert.Single(fake.Sent);
        Assert.Equal("https://api.amazon.com/auth/deregister", sent.Uri.ToString());
        Assert.Equal("bearer Atna|token", sent.Header("Authorization"));
    }
}
