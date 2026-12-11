using LANCommander.Amazon.Auth;
using Microsoft.AspNetCore.DataProtection;

namespace LANCommander.Plugins.Amazon.Storage;

/// <summary>A linked Amazon account, as the UI sees it. Carries no tokens.</summary>
public sealed record AmazonAccount(
    Guid Id,
    string UserId,
    string Name,
    DateTimeOffset LinkedOn,
    bool NeedsReauthentication,
    string? LastError);

/// <summary>An account as it is written to disk, with its tokens encrypted.</summary>
public sealed record StoredAmazonAccount
{
    public Guid Id { get; init; }
    public string UserId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public DateTimeOffset LinkedOn { get; init; }
    public bool NeedsReauthentication { get; init; }
    public string? LastError { get; init; }

    /// <summary>The registered device's serial; not secret, but tied to the tokens.</summary>
    public string DeviceSerial { get; init; } = string.Empty;

    public string ProtectedAccessToken { get; init; } = string.Empty;
    public string ProtectedRefreshToken { get; init; } = string.Empty;
    public DateTimeOffset AccessTokenExpiresOn { get; init; }
}

/// <summary>
/// Keeps the linked Amazon accounts and their tokens. As in the GOG plugin, tokens are encrypted
/// with a key ring of the plugin's own beside its state, so they survive restarts and container
/// rebuilds for as long as the data directory does.
/// </summary>
public sealed class AmazonAccountStore
{
    private const string Purpose = "LANCommander.Plugins.Amazon.Tokens";

    private readonly AmazonPluginPaths _paths;
    private readonly IDataProtector _protector;
    private readonly Lock _lock = new();
    private List<StoredAmazonAccount>? _accounts;

    public AmazonAccountStore(AmazonPluginPaths paths)
        : this(paths, DataProtectionProvider.Create(new DirectoryInfo(paths.Keys)))
    {
    }

    public AmazonAccountStore(AmazonPluginPaths paths, IDataProtectionProvider protection)
    {
        _paths = paths;
        _protector = protection.CreateProtector(Purpose);
    }

    /// <summary>Raised after any account is added, changed or removed.</summary>
    public event Action? Changed;

    public IReadOnlyList<AmazonAccount> GetAll()
    {
        lock (_lock)
            return Accounts.Select(ToAccount).OrderBy(account => account.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public AmazonAccount? Get(Guid id)
    {
        lock (_lock)
            return Accounts.FirstOrDefault(account => account.Id == id) is { } stored ? ToAccount(stored) : null;
    }

    /// <summary>Links an account, or replaces the credentials of one already linked.</summary>
    /// <returns>The account, and the credentials it had before (to deregister that device), if any.</returns>
    public (AmazonAccount Account, AmazonCredentials? Replaced) Link(AmazonCredentials credentials)
    {
        AmazonAccount linked;
        AmazonCredentials? replaced;

        lock (_lock)
        {
            var existing = Accounts.FirstOrDefault(account => account.UserId == credentials.UserId);
            replaced = existing is null ? null : Unprotect(existing);

            var stored = Protect(new StoredAmazonAccount
            {
                Id = existing?.Id ?? Guid.NewGuid(),
                UserId = credentials.UserId,
                Name = string.IsNullOrWhiteSpace(credentials.Name) ? credentials.UserId : credentials.Name,
                LinkedOn = existing?.LinkedOn ?? DateTimeOffset.UtcNow,
            }, credentials);

            Replace(existing, stored);
            linked = ToAccount(stored);
        }

        Changed?.Invoke();

        return (linked, replaced);
    }

    /// <summary>An account's credentials, or null when it is not linked or they can't be read.</summary>
    public AmazonCredentials? GetCredentials(Guid id)
    {
        lock (_lock)
            return Accounts.FirstOrDefault(account => account.Id == id) is { } stored ? Unprotect(stored) : null;
    }

    /// <summary>Stores a refreshed access token, clearing any earlier failure.</summary>
    public void UpdateCredentials(Guid id, AmazonCredentials credentials)
    {
        lock (_lock)
        {
            var existing = Accounts.FirstOrDefault(account => account.Id == id);

            if (existing is null)
                return;

            Replace(existing, Protect(existing with { NeedsReauthentication = false, LastError = null }, credentials));
        }

        Changed?.Invoke();
    }

    /// <summary>Records that Amazon no longer accepts an account's sign-in.</summary>
    public void MarkNeedsReauthentication(Guid id, string reason)
    {
        lock (_lock)
        {
            var existing = Accounts.FirstOrDefault(account => account.Id == id);

            if (existing is null)
                return;

            Replace(existing, existing with { NeedsReauthentication = true, LastError = reason });
        }

        Changed?.Invoke();
    }

    public bool Remove(Guid id)
    {
        lock (_lock)
        {
            if (Accounts.RemoveAll(account => account.Id == id) == 0)
                return false;

            Save();
        }

        Changed?.Invoke();

        return true;
    }

    private List<StoredAmazonAccount> Accounts
        => _accounts ??= JsonFile.Read(_paths.Accounts, AmazonJsonContext.Default.ListStoredAmazonAccount) ?? [];

    private StoredAmazonAccount Protect(StoredAmazonAccount account, AmazonCredentials credentials) => account with
    {
        DeviceSerial = credentials.DeviceSerial,
        ProtectedAccessToken = _protector.Protect(credentials.AccessToken),
        ProtectedRefreshToken = _protector.Protect(credentials.RefreshToken),
        AccessTokenExpiresOn = credentials.ExpiresOn,
    };

    private AmazonCredentials? Unprotect(StoredAmazonAccount stored)
    {
        if (stored.ProtectedRefreshToken.Length == 0)
            return null;

        try
        {
            return new AmazonCredentials(
                stored.UserId,
                stored.Name,
                stored.DeviceSerial,
                stored.ProtectedAccessToken.Length == 0 ? "" : _protector.Unprotect(stored.ProtectedAccessToken),
                _protector.Unprotect(stored.ProtectedRefreshToken),
                stored.AccessTokenExpiresOn);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // The key ring was lost or replaced; the account has to be linked again.
            return null;
        }
    }

    /// <remarks>Called with the lock held.</remarks>
    private void Replace(StoredAmazonAccount? existing, StoredAmazonAccount replacement)
    {
        if (existing is not null)
            Accounts[Accounts.IndexOf(existing)] = replacement;
        else
            Accounts.Add(replacement);

        Save();
    }

    private void Save() => JsonFile.Write(_paths.Accounts, Accounts, AmazonJsonContext.Default.ListStoredAmazonAccount);

    private static AmazonAccount ToAccount(StoredAmazonAccount stored) => new(
        stored.Id,
        stored.UserId,
        stored.Name,
        stored.LinkedOn,
        stored.NeedsReauthentication,
        stored.LastError);
}
