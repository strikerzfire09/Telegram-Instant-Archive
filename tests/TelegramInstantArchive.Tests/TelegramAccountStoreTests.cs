using TelegramInstantArchive.Core;
using Xunit;

namespace TelegramInstantArchive.Tests;

public sealed class TelegramAccountStoreTests
{
    [Fact]
    public async Task Accounts_ArePersistedAndUseSeparateSessionDirectories()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var store = new TelegramAccountStore(directory);
            var first = await store.AddOrSelectAsync("+1 (555) 123-4567");
            var second = await store.AddOrSelectAsync("+44 20 1234 5678");
            var reloadedStore = new TelegramAccountStore(directory);
            var reloaded = await reloadedStore.LoadAsync();

            Assert.Equal(2, reloaded.Accounts.Count);
            Assert.Equal(second.SelectedAccountId, reloaded.SelectedAccountId);
            Assert.NotEqual(first.Accounts[0].Id, second.SelectedAccountId);
            Assert.NotEqual(
                reloadedStore.GetSessionDirectory(first.Accounts[0].Id),
                reloadedStore.GetSessionDirectory(second.SelectedAccountId!));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task PhoneNumberFormatting_DoesNotCreateDuplicateAccounts()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var store = new TelegramAccountStore(directory);
            var first = await store.AddOrSelectAsync("+1 (555) 123-4567");
            var second = await store.AddOrSelectAsync("1-555-123-4567");

            Assert.Equal(first.SelectedAccountId, second.SelectedAccountId);
            Assert.Single(second.Accounts);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ExistingSession_IsLoadedAsLegacyAccount()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "telegram.session"), string.Empty);
            var store = new TelegramAccountStore(directory);
            var state = await store.LoadAsync();

            Assert.Equal("legacy", state.SelectedAccountId);
            Assert.Equal(directory, store.GetSessionDirectory("legacy"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RemoveAccount_RemovesSessionDirectoryAndUpdatesSelection()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var store = new TelegramAccountStore(directory);
            var first = await store.AddOrSelectAsync("+1 555 111 2222");
            var firstId = first.SelectedAccountId!;
            var firstSessionDirectory = store.GetSessionDirectory(firstId);
            Directory.CreateDirectory(firstSessionDirectory);
            await File.WriteAllTextAsync(
                Path.Combine(firstSessionDirectory, "telegram.session"),
                "test");

            var second = await store.AddOrSelectAsync("+44 20 3333 4444");
            var state = await store.RemoveAsync(second.SelectedAccountId!);

            Assert.DoesNotContain(state.Accounts, account => account.Id == second.SelectedAccountId);
            Assert.Equal(firstId, state.SelectedAccountId);
            Assert.False(Directory.Exists(store.GetSessionDirectory(second.SelectedAccountId!)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task PhoneNumber_IsStoredInSecureStoreAndRemovedWithAccount()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var secureStore = new FakeSecureCredentialStore();
            var store = new TelegramAccountStore(directory, secureStore);
            var state = await store.AddOrSelectAsync("+1 (555) 123-4567");
            var accountId = state.SelectedAccountId!;

            await store.SavePhoneNumberAsync(accountId, "+1 (555) 123-4567");
            var reloadedStore = new TelegramAccountStore(directory, secureStore);
            await reloadedStore.LoadAsync();

            Assert.Equal("+1 (555) 123-4567", await reloadedStore.GetPhoneNumberAsync(accountId));
            await reloadedStore.RemoveAsync(accountId);
            Assert.Null(await secureStore.GetAsync($"telegram-account-phone-{accountId}"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"TelegramAccountStoreTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class FakeSecureCredentialStore : ISecureCredentialStore
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

        public ValueTask<string?> GetAsync(string key, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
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
}
