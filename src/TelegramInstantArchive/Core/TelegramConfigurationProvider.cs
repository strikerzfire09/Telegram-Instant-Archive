using System.Text.Json;
using Latchkey;

namespace TelegramInstantArchive.Core;

public interface ITelegramConfigurationProvider
{
    Task<bool> HasValidCredentialsAsync(CancellationToken cancellationToken = default);
    Task<TelegramApiCredentials?> GetCredentialsAsync(CancellationToken cancellationToken = default);
    Task SaveCredentialsAsync(TelegramApiCredentials credentials, CancellationToken cancellationToken = default);
    Task ClearCredentialsAsync(CancellationToken cancellationToken = default);
}

public interface ISecureCredentialStore
{
    ValueTask<string?> GetAsync(string key, CancellationToken cancellationToken = default);
    ValueTask SetAsync(string key, string value, CancellationToken cancellationToken = default);
    ValueTask DeleteAsync(string key, CancellationToken cancellationToken = default);
}

public enum TelegramCredentialSource
{
    Missing,
    ProcessEnvironment,
    DotEnv,
    EnvironmentAndDotEnv,
    SecureStore
}

public sealed class TelegramCredentialStorageException(string message) : Exception(message);

public sealed class TelegramConfigurationProvider : ITelegramConfigurationProvider
{
    private const string StoredCredentialsKey = "telegram-api-credentials";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ISecureCredentialStore _secureStore;
    private readonly string? _dotenvPath;
    private readonly Func<string, string?> _environmentReader;

    public TelegramCredentialSource CredentialSource { get; private set; } = TelegramCredentialSource.Missing;
    public string? ConfigurationError { get; private set; }

    public TelegramConfigurationProvider(
        ISecureCredentialStore secureStore,
        string? dotenvPath = null,
        Func<string, string?>? environmentReader = null)
    {
        _secureStore = secureStore;
        _dotenvPath = dotenvPath;
        _environmentReader = environmentReader ?? Environment.GetEnvironmentVariable;
    }

    public async Task<bool> HasValidCredentialsAsync(CancellationToken cancellationToken = default) =>
        await GetCredentialsAsync(cancellationToken) is not null;

    public async Task<TelegramApiCredentials?> GetCredentialsAsync(
        CancellationToken cancellationToken = default)
    {
        CredentialSource = TelegramCredentialSource.Missing;
        var hasEnvironmentId = !string.IsNullOrWhiteSpace(_environmentReader("TELEGRAM_API_ID"));
        var hasEnvironmentHash = !string.IsNullOrWhiteSpace(_environmentReader("TELEGRAM_API_HASH"));
        if (TelegramApiCredentials.TryLoad(
                out var configuredCredentials, out var configurationError, _dotenvPath, _environmentReader))
        {
            CredentialSource = hasEnvironmentId && hasEnvironmentHash
                ? TelegramCredentialSource.ProcessEnvironment
                : hasEnvironmentId || hasEnvironmentHash
                    ? TelegramCredentialSource.EnvironmentAndDotEnv
                    : TelegramCredentialSource.DotEnv;
            ConfigurationError = null;
            return configuredCredentials;
        }

        ConfigurationError = configurationError;
        string? serialized;
        try
        {
            serialized = await _secureStore.GetAsync(StoredCredentialsKey, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            throw new TelegramCredentialStorageException(
                "Could not read Telegram credentials from secure storage. Check that your operating-system credential service is available.");
        }

        if (string.IsNullOrWhiteSpace(serialized))
        {
            CredentialSource = TelegramCredentialSource.Missing;
            return null;
        }

        try
        {
            var storedCredentials = JsonSerializer.Deserialize<TelegramApiCredentials>(serialized, JsonOptions);
            if (storedCredentials is null ||
                !TelegramApiCredentials.TryCreate(storedCredentials.ApiId, storedCredentials.ApiHash, out var validCredentials))
                throw new JsonException();

            CredentialSource = TelegramCredentialSource.SecureStore;
            ConfigurationError = null;
            return validCredentials;
        }
        catch (JsonException)
        {
            throw new TelegramCredentialStorageException(
                "The saved Telegram API credentials are invalid. Enter them again to continue.");
        }
    }

    public async Task SaveCredentialsAsync(
        TelegramApiCredentials credentials,
        CancellationToken cancellationToken = default)
    {
        if (!TelegramApiCredentials.TryCreate(credentials.ApiId, credentials.ApiHash, out var validCredentials))
            throw new ArgumentException("Enter a positive API ID and a non-empty API hash.", nameof(credentials));

        try
        {
            var serialized = JsonSerializer.Serialize(validCredentials, JsonOptions);
            await _secureStore.SetAsync(StoredCredentialsKey, serialized, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (TelegramCredentialStorageException)
        {
            throw;
        }
        catch
        {
            throw new TelegramCredentialStorageException(
                "Could not save Telegram credentials securely. Check that your operating-system credential service is available.");
        }
    }

    public async Task ClearCredentialsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _secureStore.DeleteAsync(StoredCredentialsKey, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            throw new TelegramCredentialStorageException(
                "Could not remove Telegram credentials from secure storage.");
        }
    }
}

public sealed class LatchkeySecureCredentialStore : ISecureCredentialStore
{
    private readonly Lazy<ILatchkey> _store =
        new(() => LatchkeyFactory.Create("org.telegraminstantarchive"));

    public ValueTask<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
        _store.Value.GetAsync(key, cancellationToken);

    public ValueTask SetAsync(string key, string value, CancellationToken cancellationToken = default) =>
        _store.Value.SetAsync(key, value, cancellationToken);

    public async ValueTask DeleteAsync(string key, CancellationToken cancellationToken = default) =>
        _ = await _store.Value.DeleteAsync(key, cancellationToken);
}
