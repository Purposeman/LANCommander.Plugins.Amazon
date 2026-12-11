using System.Collections.Concurrent;
using LANCommander.Amazon.Api;
using LANCommander.Amazon.Auth;
using LANCommander.Amazon.Library;
using LANCommander.Plugins.Amazon.Storage;
using Microsoft.Extensions.Logging;

namespace LANCommander.Plugins.Amazon.Api;

/// <summary>A game an account owns, with the version Amazon currently serves.</summary>
public sealed record AmazonOwnedGame(Guid AccountId, Entitlement Entitlement, string? LiveVersionId)
{
    public string ProductId => Entitlement.Product.Id;
    public string EntitlementId => Entitlement.Id;
    public string Title => Entitlement.Product.Title ?? Entitlement.Product.Id;

    /// <summary>Wide artwork for the list, else the square icon.</summary>
    public string? ImageUrl => Entitlement.Product.Details?.BackgroundUrl1
                               ?? Entitlement.Product.Details?.PrimeGamingImageUrl
                               ?? Entitlement.Product.ProductDetail?.IconUrl;

    public string? Developer => Entitlement.Product.Details?.Developer;
    public int? ReleaseYear => Entitlement.Product.Details?.ReleaseDate?.Year;
    public int? SteamAppId => Entitlement.Product.Details?.SteamAppId;
}

/// <summary>Keeps each account's library for a few minutes.</summary>
public sealed class AmazonLibraryCache(TimeProvider? time = null)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset ReadOn, IReadOnlyList<AmazonOwnedGame> Games)> _libraries = new();

    /// <summary>Raised after an account's library is read or forgotten. May be raised on any thread.</summary>
    public event Action? Changed;

    public bool TryGet(Guid accountId, out IReadOnlyList<AmazonOwnedGame> games)
    {
        if (_libraries.TryGetValue(accountId, out var cached) && _time.GetUtcNow() - cached.ReadOn < Lifetime)
        {
            games = cached.Games;
            return true;
        }

        games = [];
        return false;
    }

    public void Set(Guid accountId, IReadOnlyList<AmazonOwnedGame> games)
    {
        _libraries[accountId] = (_time.GetUtcNow(), games);
        Changed?.Invoke();
    }

    public DateTimeOffset? ReadOn(Guid accountId)
        => _libraries.TryGetValue(accountId, out var cached) && _time.GetUtcNow() - cached.ReadOn < Lifetime ? cached.ReadOn : null;

    public int? Count(Guid accountId) => TryGet(accountId, out var games) ? games.Count : null;

    public int? DistinctCount()
    {
        var now = _time.GetUtcNow();
        var current = _libraries.Values.Where(cached => now - cached.ReadOn < Lifetime).ToList();

        return current.Count == 0 ? null : current.SelectMany(cached => cached.Games).Select(game => game.ProductId).Distinct().Count();
    }

    /// <summary>A game from any kept library, e.g. for its artwork.</summary>
    public AmazonOwnedGame? Find(string productId)
        => string.IsNullOrEmpty(productId)
            ? null
            : _libraries.Values.SelectMany(cached => cached.Games).FirstOrDefault(game => game.ProductId == productId);

    public void Invalidate(Guid accountId)
    {
        if (_libraries.TryRemove(accountId, out _))
            Changed?.Invoke();
    }
}

/// <summary>Reads the games linked accounts own, with their current versions.</summary>
public sealed class AmazonLibraryService(
    AmazonDistributionClient api,
    AmazonSessionManager sessions,
    AmazonAccountStore accounts,
    AmazonLibraryCache cache,
    ILogger<AmazonLibraryService> logger)
{
    /// <summary>
    /// One account's games, or every linked account's when <paramref name="accountId"/> is null. A
    /// game owned on more than one account is listed once.
    /// </summary>
    public async Task<(IReadOnlyList<AmazonOwnedGame> Games, IReadOnlyList<string> Problems)> GetOwnedGamesAsync(
        Guid? accountId, bool refresh, CancellationToken cancellationToken = default)
    {
        var games = new List<AmazonOwnedGame>();
        var seen = new HashSet<string>();
        var problems = new List<string>();

        foreach (var account in accounts.GetAll().Where(account => accountId is null || account.Id == accountId))
        {
            if (account.NeedsReauthentication)
            {
                problems.Add($"{account.Name} has to be linked again.");
                continue;
            }

            if (refresh)
                cache.Invalidate(account.Id);

            if (!cache.TryGet(account.Id, out var owned))
            {
                try
                {
                    owned = await sessions.CallAsync(account.Id, async credentials =>
                    {
                        var entitlements = await api.GetEntitlementsAsync(credentials, cancellationToken);
                        var versions = await LiveVersionsAsync(credentials, entitlements, cancellationToken);

                        return (IReadOnlyList<AmazonOwnedGame>)entitlements
                            .Select(entitlement => new AmazonOwnedGame(account.Id, entitlement, versions.GetValueOrDefault(entitlement.Product.Id)))
                            .ToList();
                    }, cancellationToken);

                    cache.Set(account.Id, owned);
                }
                catch (Exception exception) when (exception is AmazonSignInException or AmazonApiException or HttpRequestException)
                {
                    problems.Add($"Could not read the library of {account.Name}: {exception.Message}");
                    continue;
                }
            }

            games.AddRange(owned.Where(game => seen.Add(game.ProductId)));
        }

        return (games.OrderBy(game => game.Title, StringComparer.CurrentCultureIgnoreCase).ToList(), problems);
    }

    // Versions are a nicety; a failure here shouldn't hide the library.
    private async Task<IReadOnlyDictionary<string, string>> LiveVersionsAsync(
        AmazonCredentials credentials, IReadOnlyList<Entitlement> entitlements, CancellationToken cancellationToken)
    {
        try
        {
            return await api.GetLiveVersionIdsAsync(credentials, entitlements.Select(entitlement => entitlement.Product.Id), cancellationToken);
        }
        catch (AmazonApiException exception) when (!exception.IsUnauthorized)
        {
            logger.LogWarning("Could not read the games' current versions from Amazon: {Message}", exception.Message);
            return new Dictionary<string, string>();
        }
    }
}

/// <summary>
/// Sign-ins in progress. The code Amazon hands back only works with the verifier and device serial
/// the sign-in page was opened with, so those are kept here until the address is pasted.
/// </summary>
public sealed class AmazonPendingLogins(TimeProvider? time = null)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _lock = new();
    private AmazonLogin? _current;

    /// <summary>The sign-in to open: the one in progress, or a new one.</summary>
    public AmazonLogin Current()
    {
        lock (_lock)
        {
            if (_current is null || _time.GetUtcNow() - _current.CreatedOn > Lifetime)
                _current = AmazonLogin.Create(_time);

            return _current;
        }
    }

    /// <summary>Starts over, after a sign-in was used or refused.</summary>
    public void Reset()
    {
        lock (_lock)
            _current = null;
    }
}

/// <summary>Links an account from the address an administrator pastes back after signing in.</summary>
public sealed class AmazonAccountLinker(
    AmazonAuthClient auth,
    AmazonAccountStore accounts,
    AmazonPendingLogins logins,
    ILogger<AmazonAccountLinker> logger)
{
    /// <exception cref="ArgumentException">Nothing that looks like a code was pasted.</exception>
    /// <exception cref="AmazonApiException">Amazon refused the code.</exception>
    public async Task<AmazonAccount> LinkAsync(string pasted, CancellationToken cancellationToken = default)
    {
        var code = AmazonLogin.ParseCode(pasted)
                   ?? throw new ArgumentException(
                       "Paste the whole address Amazon lands on after you sign in. It contains \"openid.oa2.authorization_code\".");

        AmazonCredentials credentials;

        try
        {
            credentials = await auth.RegisterAsync(logins.Current(), code, cancellationToken);
        }
        finally
        {
            // A code works once; whatever happened, the next attempt starts a new sign-in.
            logins.Reset();
        }

        var (account, replaced) = accounts.Link(credentials);

        // Linking the same account again registers a new device; retire the old one.
        if (replaced is not null && replaced.DeviceSerial != credentials.DeviceSerial)
            await DeregisterQuietlyAsync(replaced, cancellationToken);

        return account;
    }

    /// <summary>Unlinks an account and removes its device from the Amazon account.</summary>
    public async Task UnlinkAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var credentials = accounts.GetCredentials(accountId);

        accounts.Remove(accountId);

        if (credentials is not null)
            await DeregisterQuietlyAsync(credentials, cancellationToken);
    }

    private async Task DeregisterQuietlyAsync(AmazonCredentials credentials, CancellationToken cancellationToken)
    {
        try
        {
            await auth.DeregisterAsync(await auth.EnsureFreshAsync(credentials, cancellationToken), cancellationToken);
        }
        catch (Exception exception) when (exception is AmazonApiException or HttpRequestException)
        {
            // It can be removed by hand under the Amazon account's devices.
            logger.LogWarning("Could not remove device {Serial} from the Amazon account: {Message}", credentials.DeviceSerial, exception.Message);
        }
    }
}
