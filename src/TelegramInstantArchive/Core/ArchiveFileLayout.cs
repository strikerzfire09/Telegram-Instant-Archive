using System.Text;

namespace TelegramInstantArchive.Core;

public static class ArchiveFileLayout
{
    public static string Root => Path.Combine(AppContext.BaseDirectory, "archived");

    private static string MessageDirectory(string root, string kind, string title, long peerId) =>
        Path.Combine(root, kind == "group" ? "Groups" : "Channels",
            $"{SafeSegment(title)} [{peerId}]", "Messages");

    public static string AttachmentPath(string root, string kind, string title, long peerId,
        long messageId, string category, string fileName) =>
        Path.Combine(MessageDirectory(root, kind, title, peerId), SafeSegment(category),
            $"{messageId}_{SafeSegment(fileName)}");

    public static async Task WriteMessageAsync(string root, ArchivedMessage message,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(message.Text))
            return;

        var path = MessageTextPath(root, message);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var text = $"{message.SourceName}\n{message.SentAt:O}\nMessage ID: {message.Id}\n\n{message.Text}";
        if (!File.Exists(path))
            await File.WriteAllTextAsync(path, text, Encoding.UTF8, cancellationToken);
    }

    public static string MessageTextPath(string root, ArchivedMessage message) =>
        Path.Combine(MessageDirectory(root, message.PeerKind, message.SourceName, message.PeerId),
            "Text", $"{message.SentAt.UtcDateTime:yyyy-MM-dd_HH-mm-ss}_{message.Id}.txt");

    public static async Task PrepareAsync(string previousDataDirectory)
    {
        Directory.CreateDirectory(Root);
        var database = Path.Combine(Root, "archive.db");
        var previousDatabase = Path.Combine(previousDataDirectory, "archive.db");
        if (File.Exists(database) || !File.Exists(previousDatabase))
            return;

        // Work on a copy. The original database and media remain untouched.
        var temporary = Path.Combine(Root, $"archive-migration-{Guid.NewGuid():N}.db");
        using (var previous = new ArchiveStore(previousDatabase))
            await previous.BackupDatabaseAsync(temporary);

        using (var migrated = new ArchiveStore(temporary))
        {
            await migrated.InitializeAsync();
            var messages = await migrated.SearchMessagesAsync(null, null, null, null, limit: -1);
            foreach (var message in messages)
                await WriteMessageAsync(Root, message);

            var attachments = await migrated.GetAttachmentsAsync(limit: -1);
            foreach (var attachment in attachments)
            {
                if (attachment.LocalPath is null)
                    continue;

                var destination = AttachmentPath(Root, attachment.PeerKind, attachment.SourceName,
                    attachment.PeerId, attachment.MessageId, attachment.Category, attachment.FileName);
                if (attachment.State == "completed")
                {
                    if (!File.Exists(attachment.LocalPath))
                        continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    if (!File.Exists(destination))
                        File.Copy(attachment.LocalPath, destination);
                }
                await migrated.SaveAttachmentAsync(attachment with { LocalPath = destination });
            }
        }
        File.Move(temporary, database);
    }

    private static string SafeSegment(string value)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var cleaned = new string(value.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray())
            .Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
            return "Telegram";
        return cleaned[..Math.Min(120, cleaned.Length)];
    }
}
