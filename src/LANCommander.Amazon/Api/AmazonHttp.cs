using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LANCommander.Amazon.Api;

/// <summary>Request plumbing shared by the auth and distribution clients.</summary>
internal static class AmazonHttp
{
    /// <summary>What the Amazon Games app sends; nile does the same.</summary>
    public const string UserAgent = "AGSLauncher/1.0.0";

    public const string AppName = "AGSLauncher for Windows";
    public const string AppVersion = "1.0.0";

    public static HttpRequestMessage Post(string url, JsonNode body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(body),
        };

        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

        return request;
    }

    /// <summary>Sends the request and reads the JSON answer; anything but success throws.</summary>
    public static async Task<JsonNode> SendAsync(HttpClient http, HttpRequestMessage request, string what, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;

        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new AmazonApiException($"{what}: could not reach Amazon ({ex.Message}).", inner: ex);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
                throw new AmazonApiException($"{what}: Amazon answered {(int)response.StatusCode} {response.ReasonPhrase}.", response.StatusCode, text);

            try
            {
                return JsonNode.Parse(text) ?? throw new JsonException("empty response");
            }
            catch (JsonException ex)
            {
                throw new AmazonApiException($"{what}: the answer could not be read.", response.StatusCode, text, ex);
            }
        }
    }

    public static string RequiredString(JsonNode? node, string what, params string[] path)
    {
        foreach (var name in path)
            node = node?[name];

        return node?.GetValueKind() == JsonValueKind.String && node.GetValue<string>() is { Length: > 0 } value
            ? value
            : throw new AmazonApiException($"{what}: the answer has no {string.Join('.', path)}.", body: node?.ToJsonString());
    }
}
