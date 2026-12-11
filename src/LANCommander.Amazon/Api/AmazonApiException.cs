using System.Net;

namespace LANCommander.Amazon.Api;

/// <summary>An Amazon endpoint answered with an error, or with something that couldn't be read.</summary>
/// <param name="message">What was being done, and what went wrong.</param>
/// <param name="statusCode">The HTTP status, when there was a response.</param>
/// <param name="body">The start of the response body, for the log.</param>
public sealed class AmazonApiException(string message, HttpStatusCode? statusCode = null, string? body = null, Exception? inner = null)
    : Exception(message, inner)
{
    public HttpStatusCode? StatusCode { get; } = statusCode;

    /// <summary>At most 2000 characters of the response body.</summary>
    public string? Body { get; } = body is { Length: > 2000 } ? body[..2000] : body;

    /// <summary>The tokens or the device are no longer accepted; the account must be linked again.</summary>
    public bool IsUnauthorized => StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
}
