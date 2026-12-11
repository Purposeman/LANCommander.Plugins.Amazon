using System.Collections.Concurrent;
using LANCommander.Amazon.Api;
using LANCommander.Amazon.Auth;
using LANCommander.Plugins.Amazon.Storage;
using Microsoft.Extensions.Logging;

namespace LANCommander.Plugins.Amazon.Api;

/// <summary>An account can't be used until it is linked again.</summary>
public sealed class AmazonSignInException(string message) : Exception(message);

/// <summary>
/// Hands out credentials whose access token is good to use, refreshing it when it is about to
/// expire, and notes an account whose sign-in Amazon has stopped accepting.
/// </summary>
public sealed class AmazonSessionManager(AmazonAccountStore accounts, AmazonAuthClient auth, ILogger<AmazonSessionManager> logger)
{
    // Static, because the manager is created per use; refreshes for one account are serialized.
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> Locks = new();

    /// <exception cref="AmazonSignInException">The account has to be linked again.</exception>
    public async Task<AmazonCredentials> GetCredentialsAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var gate = Locks.GetOrAdd(accountId, _ => new SemaphoreSlim(1, 1));

        await gate.WaitAsync(cancellationToken);

        try
        {
            var account = accounts.Get(accountId)
                          ?? throw new AmazonSignInException("That Amazon account is no longer linked.");

            if (account.NeedsReauthentication)
                throw new AmazonSignInException($"Amazon account {account.Name} has to be linked again.");

            var credentials = accounts.GetCredentials(accountId);

            if (credentials is null)
            {
                accounts.MarkNeedsReauthentication(accountId, "The stored sign-in could not be read.");

                throw new AmazonSignInException($"Amazon account {account.Name} has to be linked again.");
            }

            if (credentials.AccessToken.Length > 0 && !credentials.IsExpired(DateTimeOffset.UtcNow))
                return credentials;

            try
            {
                var refreshed = await auth.RefreshAsync(credentials, cancellationToken);

                accounts.UpdateCredentials(accountId, refreshed);

                return refreshed;
            }
            catch (AmazonApiException exception) when (exception.IsUnauthorized || exception.StatusCode is System.Net.HttpStatusCode.BadRequest)
            {
                logger.LogWarning("Amazon refused to refresh the sign-in of {Name}: {Message}", account.Name, exception.Message);

                accounts.MarkNeedsReauthentication(accountId, exception.Message);

                throw new AmazonSignInException($"Amazon no longer accepts the sign-in of {account.Name}. Link it again on the Accounts page.");
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Runs a call with fresh credentials. If Amazon answers that it doesn't accept them, the account
    /// is marked to be linked again.
    /// </summary>
    public async Task<T> CallAsync<T>(Guid accountId, Func<AmazonCredentials, Task<T>> call, CancellationToken cancellationToken = default)
    {
        var credentials = await GetCredentialsAsync(accountId, cancellationToken);

        try
        {
            return await call(credentials);
        }
        catch (AmazonApiException exception) when (exception.IsUnauthorized)
        {
            accounts.MarkNeedsReauthentication(accountId, exception.Message);

            throw new AmazonSignInException($"Amazon no longer accepts the sign-in of {credentials.Name ?? credentials.UserId}. Link it again on the Accounts page.");
        }
    }
}
