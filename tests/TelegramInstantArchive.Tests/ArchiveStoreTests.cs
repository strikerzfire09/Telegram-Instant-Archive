using TelegramInstantArchive.Core;
using Xunit;

namespace TelegramInstantArchive.Tests;

public sealed class ArchiveStoreTests
{
    [Fact]
    public async Task DuplicateMessagesAreIgnoredAndSearchTreatsWildcardsLiterally()
    {
        using var database = new TemporaryDatabase();
        await database.Store.InitializeAsync();
        var message = new ArchivedMessage(
            42, 9001, "channel", "News", "Discount is 100% real",
            DateTimeOffset.Parse("2025-03-01T10:15:00Z"), null);

        Assert.True(await database.Store.SaveMessageAsync(message));
        Assert.False(await database.Store.SaveMessageAsync(message));

        var matching = await database.Store.SearchMessagesAsync("100%", null, null, null);
        var nonMatching = await database.Store.SearchMessagesAsync("100x", null, null, null);
        Assert.Single(matching);
        Assert.Empty(nonMatching);
        Assert.Equal(1, (await database.Store.GetStatisticsAsync()).Messages);
    }

    [Fact]
    public async Task RemovingMonitoringPreservesArchivedContentAndCategoryFiltersWork()
    {
        using var database = new TemporaryDatabase();
        await database.Store.InitializeAsync();
        var chat = new TelegramConversation(700, "group", "Study Group", null, true);
        await database.Store.SaveConversationAsync(chat);
        await database.Store.SaveMessageAsync(new ArchivedMessage(
            5, 700, "group", "Study Group", "The notes are attached",
            DateTimeOffset.Parse("2025-04-02T08:00:00Z"), "album-1"));
        await database.Store.SaveAttachmentAsync(new AttachmentRecord(
            0, 700, "group", 5, "Study Group", "notes.pdf", "Documents",
            @"C:\archive\notes.pdf", 1200, "completed", 1, null));

        var byCategory = await database.Store.SearchMessagesAsync(null, "group", null, null, "Documents");
        var wrongCategory = await database.Store.SearchMessagesAsync(null, "group", null, null, "Images");
        Assert.Single(byCategory);
        Assert.Empty(wrongCategory);

        await database.Store.RemoveConversationAsync(700, "group");
        Assert.Empty(await database.Store.GetConversationsAsync("group"));
        Assert.Single(await database.Store.SearchMessagesAsync("notes", "group", null, null));
        Assert.Equal(1, (await database.Store.GetStatisticsAsync()).Files);
    }

    [Fact]
    public async Task DisabledConversationIsNotCountedAsAnEnabledMonitor()
    {
        using var database = new TemporaryDatabase();
        await database.Store.InitializeAsync();
        await database.Store.SaveConversationAsync(
            new TelegramConversation(17, "channel", "Updates", "updates", false));
        await database.Store.SetConversationEnabledAsync(17, "channel", false);

        var conversations = await database.Store.GetConversationsAsync("channel");
        Assert.Single(conversations);
        Assert.False(conversations[0].Enabled);
    }

    [Fact]
    public async Task DatabaseBackupCanBeOpenedAsAnIndependentArchive()
    {
        using var database = new TemporaryDatabase();
        await database.Store.InitializeAsync();
        await database.Store.SaveMessageAsync(new ArchivedMessage(
            19, 88, "channel", "Daily", "Backup verification",
            DateTimeOffset.UtcNow, null));
        var backupPath = Path.Combine(database.DirectoryPath, "backup.db");

        await database.Store.BackupDatabaseAsync(backupPath);

        using var backup = new ArchiveStore(backupPath);
        Assert.Equal(1, (await backup.GetStatisticsAsync()).Messages);
    }

    [Fact]
    public async Task StartupRecoveryIncludesInterruptedTransfersButOnlyRetriesFailedOnRequest()
    {
        using var database = new TemporaryDatabase();
        await database.Store.InitializeAsync();
        foreach (var (messageId, state) in new[] { (1L, "downloading"), (2L, "failed"), (3L, "skipped") })
        {
            await database.Store.SaveAttachmentAsync(new AttachmentRecord(
                0, 3, "channel", messageId, "Source", $"file-{messageId}.bin", "Other",
                null, null, state, 1, null));
        }

        Assert.Single(await database.Store.GetRecoverableAttachmentsAsync());
        Assert.Equal(2, (await database.Store.GetRecoverableAttachmentsAsync(includeFailed: true)).Count);
    }

    private sealed class TemporaryDatabase : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "tia-tests-" + Guid.NewGuid().ToString("N"));
        public ArchiveStore Store { get; }
        public string DirectoryPath => _directory;

        public TemporaryDatabase()
        {
            Directory.CreateDirectory(_directory);
            Store = new ArchiveStore(Path.Combine(_directory, "archive.db"));
        }

        public void Dispose()
        {
            Store.Dispose();
            Directory.Delete(_directory, true);
        }
    }
}
