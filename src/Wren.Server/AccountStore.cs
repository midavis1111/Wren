using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Wren.Server;

/// <summary>Why an account's last check failed, and since when it has been failing that way.</summary>
/// <param name="Kind">badToken, expired, unreachable or accessDenied; for AWS also profileNotFound or signedOut.</param>
/// <param name="Since">The first failed check of this kind in a row.</param>
public sealed record AccountFailure(string Kind, DateTimeOffset Since);

/// <summary>A GitHub account's saved half: what its last good check found, and its token, encrypted.</summary>
/// <param name="Login">The user the token belongs to.</param>
/// <param name="Owner">The user or org whose repos it reads.</param>
/// <param name="TokenLast4">The token's last four characters, the only part kept in plain text.</param>
/// <param name="ProtectedToken">The token, DPAPI-encrypted to this Windows user, as base64.</param>
/// <param name="Permissions">What the check proved it can read.</param>
/// <param name="ExpiresAt">When GitHub says the token ends; null for none.</param>
/// <param name="RepoCount">How many repos it can see.</param>
public sealed record StoredGitHub(
    string Login, string Owner, string TokenLast4, string ProtectedToken, IReadOnlyList<string> Permissions, DateTimeOffset? ExpiresAt, int RepoCount);

/// <summary>
/// An AWS account's saved half: the profile and region it signs in with, and what its last good check found. No
/// keys: those stay in the AWS CLI's own files.
/// </summary>
/// <param name="Profile">The profile's name in the AWS config.</param>
/// <param name="Region">The region it reads.</param>
/// <param name="ProfileKind">sso or keys.</param>
/// <param name="AccountNumber">The twelve-digit account it signs in to.</param>
/// <param name="SignedInAs">The user or role it signs in as.</param>
/// <param name="PipelineCount">How many pipelines the region has.</param>
public sealed record StoredAws(string Profile, string Region, string ProfileKind, string AccountNumber, string SignedInAs, int PipelineCount);

/// <summary>One account as saved in <c>accounts.json</c>: a GitHub half or an AWS half.</summary>
/// <param name="Id">Wren's id for it, used in every address.</param>
/// <param name="Provider">github or aws.</param>
/// <param name="Name">What Settings calls it.</param>
/// <param name="CheckedAt">The last check, passed or not.</param>
/// <param name="LastGoodAt">The last check that passed.</param>
/// <param name="Failure">Why the last check failed; null when it passed.</param>
/// <param name="GitHub">The GitHub half, for a GitHub account.</param>
/// <param name="Aws">The AWS half, for an AWS account.</param>
public sealed record StoredAccount(
    string Id, string Provider, string Name, DateTimeOffset CheckedAt, DateTimeOffset? LastGoodAt, AccountFailure? Failure, StoredGitHub? GitHub, StoredAws? Aws = null);

/// <summary>
/// Saves accounts to <c>accounts.json</c> in the data folder (<c>Wren:Ops:DataFolder</c>), outside every repo. Tokens
/// are encrypted with DPAPI for the current Windows user, so the file is no use to anyone else or on another PC.
/// </summary>
public sealed class AccountStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    // Ties the ciphertext to Wren, so another program running as Mike can't simply ask DPAPI for it back.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Wren GitHub token");

    private readonly Lock _lock = new();
    private readonly string _folder;
    private readonly string _path;
    private readonly ILogger<AccountStore> _logger;
    private List<StoredAccount> _accounts;

    /// <summary>Reads the saved accounts.</summary>
    public AccountStore(OpsOptions options, ILogger<AccountStore> logger)
    {
        _folder = options.DataFolder;
        _path = Path.Combine(_folder, "accounts.json");
        _logger = logger;
        _accounts = load();
    }

    /// <summary>Every account, in the order they were added.</summary>
    public IReadOnlyList<StoredAccount> All()
    {
        lock (_lock)
            return [.. _accounts];
    }

    /// <summary>One account, or null.</summary>
    public StoredAccount? Find(string id)
    {
        lock (_lock)
            return _accounts.Find(account => account.Id == id);
    }

    /// <summary>Adds an account, or replaces the one with its id, and saves.</summary>
    public void Put(StoredAccount account)
    {
        lock (_lock)
        {
            var index = _accounts.FindIndex(existing => existing.Id == account.Id);
            if (index >= 0)
                _accounts[index] = account;
            else
                _accounts.Add(account);
            save();
        }
    }

    /// <summary>Changes an account in place and saves; false when there is no such account.</summary>
    public bool Update(string id, Func<StoredAccount, StoredAccount> change)
    {
        lock (_lock)
        {
            var index = _accounts.FindIndex(existing => existing.Id == id);
            if (index < 0)
                return false;
            _accounts[index] = change(_accounts[index]);
            save();
            return true;
        }
    }

    /// <summary>Removes an account and saves; false when there is no such account.</summary>
    public bool Remove(string id)
    {
        lock (_lock)
        {
            if (_accounts.RemoveAll(account => account.Id == id) == 0)
                return false;
            save();
            return true;
        }
    }

    /// <summary>Encrypts a token to this Windows user, as base64.</summary>
    public static string Protect(string token)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Wren keeps tokens with Windows DPAPI.");
        return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser));
    }

    /// <summary>The token <see cref="Protect"/> encrypted. Throws CryptographicException for another user's.</summary>
    public static string Unprotect(string protectedToken)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Wren keeps tokens with Windows DPAPI.");
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedToken), Entropy, DataProtectionScope.CurrentUser));
    }

    private List<StoredAccount> load()
    {
        if (!File.Exists(_path))
            return [];
        try
        {
            var saved = JsonSerializer.Deserialize<SavedAccounts>(File.ReadAllText(_path), Json);
            return saved?.Accounts?.Where(account => account?.Id is not null).ToList() ?? [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            // Moved aside, not overwritten: the next save would otherwise throw away every account it held.
            var aside = $"{_path}.unreadable-{DateTime.UtcNow:yyyyMMddHHmmss}";
            _logger.LogWarning(exception, "Couldn't read the saved accounts at {Path}; moved it to {Aside} and starting with none", _path, aside);
            try
            {
                File.Move(_path, aside);
            }
            catch (Exception moveException) when (moveException is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(moveException, "Couldn't move {Path} aside", _path);
            }
            return [];
        }
    }

    // Called under the lock. Written beside the file, then moved over it, so a crash mid-write never loses accounts.
    private void save()
    {
        Directory.CreateDirectory(_folder);
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(new SavedAccounts(_accounts), Json));
        File.Move(temporary, _path, overwrite: true);
    }

    /// <summary>The file's shape: a list under a name, so later settings can sit beside it.</summary>
    /// <param name="Accounts">Every account.</param>
    private sealed record SavedAccounts(List<StoredAccount>? Accounts);
}
