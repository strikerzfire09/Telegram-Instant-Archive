using TelegramInstantArchive;
using TelegramInstantArchive.Core;
using Xunit;

namespace TelegramInstantArchive.Tests;

public sealed class TelegramConfigurationProviderTests
{
    [Fact]
    public async Task ValidProcessEnvironment_SkipsDotEnvAndSecureStorage()
    {
        using var temporaryDirectory = new TemporaryDirectory();
        var missingDotenvPath = Path.Combine(temporaryDirectory.Path, "unreadable.env");
        var secureStore = new FakeSecureCredentialStore();
        var provider = new TelegramConfigurationProvider(
            secureStore,
            missingDotenvPath,
            name => name == "TELEGRAM_API_ID"
                ? "321"
                : name == "TELEGRAM_API_HASH"
                    ? "process-hash-value-long-enough"
                    : null);

        var credentials = await provider.GetCredentialsAsync();

        Assert.Equal(new TelegramApiCredentials("321", "process-hash-value-long-enough"), credentials);
        Assert.Equal(TelegramCredentialSource.ProcessEnvironment, provider.CredentialSource);
        Assert.Equal(0, secureStore.ReadCount);
    }

    [Fact]
    public async Task ProcessEnvironmentAndDotEnv_AreResolvedBeforeSecureStorage()
    {
        using var temporaryDirectory = new TemporaryDirectory();
        var dotenvPath = Path.Combine(temporaryDirectory.Path, ".env");
        await File.WriteAllTextAsync(dotenvPath, "TELEGRAM_API_ID=123\nTELEGRAM_API_HASH=dotenv-hash-value-long-enough");
        var secureStore = new FakeSecureCredentialStore();
        var provider = new TelegramConfigurationProvider(
            secureStore,
            dotenvPath,
            name => name == "TELEGRAM_API_ID" ? "456" : null);

        var credentials = await provider.GetCredentialsAsync();

        Assert.Equal(new TelegramApiCredentials("456", "dotenv-hash-value-long-enough"), credentials);
        Assert.Equal(TelegramCredentialSource.EnvironmentAndDotEnv, provider.CredentialSource);
        Assert.Equal(0, secureStore.ReadCount);
    }

    [Fact]
    public async Task SecureCredentials_AreUsedWhenEnvironmentAndDotEnvAreMissing()
    {
        using var temporaryDirectory = new TemporaryDirectory();
        var dotenvPath = Path.Combine(temporaryDirectory.Path, ".env");
        await File.WriteAllTextAsync(dotenvPath, string.Empty);
        var secureStore = new FakeSecureCredentialStore();
        var provider = new TelegramConfigurationProvider(secureStore, dotenvPath, _ => null);

        Assert.Null(await provider.GetCredentialsAsync());
        Assert.Equal(TelegramCredentialSource.Missing, provider.CredentialSource);

        var saved = new TelegramApiCredentials("789", "secure-hash-value-long-enough");
        await provider.SaveCredentialsAsync(saved);
        Assert.True(await provider.HasValidCredentialsAsync());
        Assert.Equal(saved, await provider.GetCredentialsAsync());
        Assert.Equal(TelegramCredentialSource.SecureStore, provider.CredentialSource);

        await provider.ClearCredentialsAsync();
        Assert.Null(await provider.GetCredentialsAsync());
    }

    [Fact]
    public async Task SecureStorageFailure_IsReportedWithoutLeakingSecretDetails()
    {
        using var temporaryDirectory = new TemporaryDirectory();
        var dotenvPath = Path.Combine(temporaryDirectory.Path, ".env");
        await File.WriteAllTextAsync(dotenvPath, string.Empty);
        const string secretMarker = "never-display-this-api-hash";
        var secureStore = new FakeSecureCredentialStore
        {
            Failure = new InvalidOperationException($"Storage failed for {secretMarker}.")
        };
        var provider = new TelegramConfigurationProvider(secureStore, dotenvPath, _ => null);

        var exception = await Assert.ThrowsAsync<TelegramCredentialStorageException>(
            () => provider.GetCredentialsAsync());

        Assert.DoesNotContain(secretMarker, exception.Message, StringComparison.Ordinal);
        Assert.Null(exception.InnerException);
    }

    [Theory]
    [InlineData(null, "ApiConfiguration")]
    [InlineData("123", "Login")]
    public void StartupPage_IsSelectedFromCredentialAvailability(string? apiId, string expectedPage)
    {
        var credentials = apiId is null
            ? null
            : new TelegramApiCredentials(apiId, "valid-api-hash-value-long-enough");

        Assert.Equal(expectedPage, MainWindow.InitialPageFor(credentials));
    }

    [Theory]
    [InlineData(null, "hash-value-that-is-long-enough")]
    [InlineData("0", "hash-value-that-is-long-enough")]
    [InlineData("not-numeric", "hash-value-that-is-long-enough")]
    [InlineData("123", "")]
    public void Credentials_RejectInvalidApiIdOrMissingHash(string? apiId, string? apiHash)
    {
        Assert.False(TelegramApiCredentials.TryCreate(apiId, apiHash, out _));
    }

    private sealed class FakeSecureCredentialStore : ISecureCredentialStore
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

        public int ReadCount { get; private set; }
        public Exception? Failure { get; init; }

        public ValueTask<string?> GetAsync(string key, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadCount++;
            if (Failure is not null)
                throw Failure;
            _values.TryGetValue(key, out var value);
            return ValueTask.FromResult(value);
        }

        public ValueTask SetAsync(string key, string value, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _values[key] = value;
            return ValueTask.CompletedTask;
        }

        public ValueTask DeleteAsync(string key, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _values.Remove(key);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), $"TelegramConfigurationTests-{Guid.NewGuid():N}");

        public TemporaryDirectory() => Directory.CreateDirectory(Path);

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
