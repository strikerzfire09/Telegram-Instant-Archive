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

    private static string CreateTemporaryDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"TelegramAccountStoreTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }
}
