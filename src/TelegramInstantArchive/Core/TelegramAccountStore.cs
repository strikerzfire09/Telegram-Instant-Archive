using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TelegramInstantArchive.Core;

public sealed record TelegramAccount(string Id, string DisplayName);

public sealed record TelegramAccountState(string? SelectedAccountId, List<TelegramAccount> Accounts)
{
    public static TelegramAccountState Empty { get; } = new(null, []);
}

public sealed class TelegramAccountStore
{
    private readonly string _dataDirectory;
    private readonly string _path;
    private readonly ISecureCredentialStore? _secureCredentialStore;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private TelegramAccountState _state = TelegramAccountState.Empty;

    public TelegramAccountStore(
        string dataDirectory,
        ISecureCredentialStore? secureCredentialStore = null)
    {
        _dataDirectory = dataDirectory;
        _secureCredentialStore = secureCredentialStore;
        Directory.CreateDirectory(dataDirectory);
        _path = Path.Combine(dataDirectory, "accounts.json");
    }

    public TelegramAccountState State => _state;

    public async Task<TelegramAccountState> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (File.Exists(_path))
            {
                await using var stream = File.OpenRead(_path);
                _state = await JsonSerializer.DeserializeAsync<TelegramAccountState>(stream, cancellationToken: cancellationToken)
                    ?? TelegramAccountState.Empty;
                Validate(_state);
            }
            else if (File.Exists(Path.Combine(_dataDirectory, "telegram.session")))
            {
                _state = new TelegramAccountState(
                    "legacy",
                    [new TelegramAccount("legacy", "Existing Telegram session")]);
            }
            else
            {
                _state = TelegramAccountState.Empty;
            }

            return _state;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TelegramAccountState> AddOrSelectAsync(
        string phoneNumber,
        CancellationToken cancellationToken = default)
    {
        var digits = new string(phoneNumber.Where(char.IsDigit).ToArray());
        if (digits.Length == 0)
            throw new ArgumentException("Enter a phone number containing digits.", nameof(phoneNumber));

        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(digits))).ToLowerInvariant();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var accounts = _state.Accounts.ToList();
            if (accounts.All(account => account.Id != id))
                accounts.Add(new TelegramAccount(id, $"Telegram account {accounts.Count + 1}"));
            _state = new TelegramAccountState(id, accounts);
            await SaveAsync(cancellationToken);
            return _state;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TelegramAccountState> EnsureLegacyAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var accounts = _state.Accounts.ToList();
            if (accounts.All(account => account.Id != "legacy"))
                accounts.Add(new TelegramAccount("legacy", "Telegram account"));
            _state = new TelegramAccountState("legacy", accounts);
            await SaveAsync(cancellationToken);
            return _state;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TelegramAccountState> SelectAsync(
        string accountId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_state.Accounts.All(account => account.Id != accountId))
                throw new InvalidOperationException("The selected Telegram account is not saved.");
            _state = _state with { SelectedAccountId = accountId };
            await SaveAsync(cancellationToken);
            return _state;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TelegramAccountState> UpdateDisplayNameAsync(
        string accountId,
        string displayName,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var accounts = _state.Accounts
                .Select(account => account.Id == accountId
                    ? account with { DisplayName = displayName }
                    : account)
                .ToList();
            _state = _state with { Accounts = accounts };
            await SaveAsync(cancellationToken);
            return _state;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SavePhoneNumberAsync(
        string accountId,
        string phoneNumber,
        CancellationToken cancellationToken = default)
    {
        if (_secureCredentialStore is null)
            throw new InvalidOperationException("Secure storage is unavailable.");
        if (string.IsNullOrWhiteSpace(phoneNumber))
            throw new ArgumentException("A phone number is required.", nameof(phoneNumber));
        if (_state.Accounts.All(account => account.Id != accountId))
            throw new InvalidOperationException("The Telegram account is not saved.");

        await _secureCredentialStore.SetAsync(PhoneNumberKey(accountId), phoneNumber.Trim(), cancellationToken);
    }

    public async Task<string?> GetPhoneNumberAsync(
        string accountId,
        CancellationToken cancellationToken = default)
    {
        if (_secureCredentialStore is null)
            throw new InvalidOperationException("Secure storage is unavailable.");
        if (_state.Accounts.All(account => account.Id != accountId))
            throw new InvalidOperationException("The Telegram account is not saved.");

        return await _secureCredentialStore.GetAsync(PhoneNumberKey(accountId), cancellationToken);
    }

    public async Task<TelegramAccountState> RemoveAsync(
        string accountId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_state.Accounts.All(account => account.Id != accountId))
                throw new InvalidOperationException("The Telegram account is not saved.");

            if (_secureCredentialStore is not null)
                await _secureCredentialStore.DeleteAsync(PhoneNumberKey(accountId), cancellationToken);

            var accounts = _state.Accounts
                .Where(account => account.Id != accountId)
                .ToList();
            var selectedAccountId = _state.SelectedAccountId == accountId
                ? accounts.FirstOrDefault()?.Id
                : _state.SelectedAccountId;
            _state = new TelegramAccountState(selectedAccountId, accounts);
            await SaveAsync(cancellationToken);

            if (accountId == "legacy")
            {
                DeleteIfExists(Path.Combine(_dataDirectory, "telegram.session"));
                DeleteIfExists(Path.Combine(_dataDirectory, "telegram-updates.state"));
            }
            else
            {
                var sessionDirectory = GetSessionDirectory(accountId);
                if (Directory.Exists(sessionDirectory))
                    Directory.Delete(sessionDirectory, recursive: true);
            }

            return _state;
        }
        finally
        {
            _gate.Release();
        }
    }

    public string GetSessionDirectory(string accountId)
    {
        if (accountId == "legacy")
            return _dataDirectory;
        if (accountId.Length != 64 || accountId.Any(character => !Uri.IsHexDigit(character)))
            throw new ArgumentException("The Telegram account identifier is invalid.", nameof(accountId));
        return Path.Combine(_dataDirectory, "accounts", accountId);
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        var temporaryPath = _path + ".tmp";
        await using (var stream = new FileStream(
                         temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(stream, _state, cancellationToken: cancellationToken);
        }
        File.Move(temporaryPath, _path, true);
    }

    private static void Validate(TelegramAccountState state)
    {
        foreach (var account in state.Accounts)
        {
            if (account.Id != "legacy" &&
                (account.Id.Length != 64 || account.Id.Any(character => !Uri.IsHexDigit(character))))
                throw new InvalidDataException("The saved Telegram account list contains an invalid identifier.");
        }

        if (state.SelectedAccountId is not null &&
            state.Accounts.All(account => account.Id != state.SelectedAccountId))
            throw new InvalidDataException("The selected Telegram account is not in the saved account list.");
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }

    private static string PhoneNumberKey(string accountId) => $"telegram-account-phone-{accountId}";
}
