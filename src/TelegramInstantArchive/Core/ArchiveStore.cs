using Microsoft.Data.Sqlite;

namespace TelegramInstantArchive.Core;

public sealed class ArchiveStore : IDisposable
{
    private readonly string _connectionString;

    public ArchiveStore(string databasePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA foreign_keys=ON;
            CREATE TABLE IF NOT EXISTS conversations (
                peer_id INTEGER NOT NULL,
                peer_kind TEXT NOT NULL,
                title TEXT NOT NULL,
                username TEXT,
                is_group INTEGER NOT NULL,
                enabled INTEGER NOT NULL DEFAULT 1,
                PRIMARY KEY(peer_kind, peer_id)
            );
            CREATE TABLE IF NOT EXISTS messages (
                peer_id INTEGER NOT NULL,
                peer_kind TEXT NOT NULL,
                message_id INTEGER NOT NULL,
                source_name TEXT NOT NULL,
                text TEXT NOT NULL,
                sent_at TEXT NOT NULL,
                album_id TEXT,
                PRIMARY KEY(peer_kind, peer_id, message_id)
            );
            CREATE TABLE IF NOT EXISTS attachments (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                peer_id INTEGER NOT NULL,
                peer_kind TEXT NOT NULL,
                message_id INTEGER NOT NULL,
                source_name TEXT NOT NULL,
                file_name TEXT NOT NULL,
                category TEXT NOT NULL,
                local_path TEXT,
                size INTEGER,
                state TEXT NOT NULL,
                attempts INTEGER NOT NULL DEFAULT 0,
                error TEXT,
                UNIQUE(peer_kind, peer_id, message_id, file_name)
            );
            CREATE INDEX IF NOT EXISTS ix_messages_sent_at ON messages(sent_at DESC);
            CREATE INDEX IF NOT EXISTS ix_messages_source ON messages(peer_kind, peer_id);
            CREATE INDEX IF NOT EXISTS ix_attachments_state ON attachments(state);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ConversationRecord>> GetConversationsAsync(
        string? kind = null, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.peer_id, c.peer_kind, c.title, c.username, c.is_group, c.enabled,
                (SELECT m.text FROM messages m
                 WHERE m.peer_id = c.peer_id AND m.peer_kind = c.peer_kind
                 ORDER BY m.sent_at DESC LIMIT 1)
            FROM conversations c
            WHERE ($kind IS NULL OR c.peer_kind = $kind)
            ORDER BY c.title COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("$kind", (object?)kind ?? DBNull.Value);
        var result = new List<ConversationRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new ConversationRecord(
                reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetInt64(4) != 0, reader.GetInt64(5) != 0,
                reader.IsDBNull(6) ? null : reader.GetString(6)));
        return result;
    }

    public async Task SaveConversationAsync(
        TelegramConversation conversation, bool enabled = true, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO conversations(peer_id, peer_kind, title, username, is_group, enabled)
            VALUES($id, $kind, $title, $username, $group, $enabled)
            ON CONFLICT(peer_kind, peer_id) DO UPDATE SET
                title=excluded.title, username=excluded.username,
                is_group=excluded.is_group, enabled=excluded.enabled;
            """;
        command.Parameters.AddWithValue("$id", conversation.PeerId);
        command.Parameters.AddWithValue("$kind", conversation.PeerKind);
        command.Parameters.AddWithValue("$title", conversation.Title);
        command.Parameters.AddWithValue("$username", (object?)conversation.Username ?? DBNull.Value);
        command.Parameters.AddWithValue("$group", conversation.IsGroup ? 1 : 0);
        command.Parameters.AddWithValue("$enabled", enabled ? 1 : 0);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task SetConversationEnabledAsync(
        long peerId, string peerKind, bool enabled, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE conversations SET enabled=$enabled WHERE peer_id=$id AND peer_kind=$kind";
        command.Parameters.AddWithValue("$enabled", enabled ? 1 : 0);
        command.Parameters.AddWithValue("$id", peerId);
        command.Parameters.AddWithValue("$kind", peerKind);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task RemoveConversationAsync(
        long peerId, string peerKind, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM conversations WHERE peer_id=$id AND peer_kind=$kind";
        command.Parameters.AddWithValue("$id", peerId);
        command.Parameters.AddWithValue("$kind", peerKind);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<bool> SaveMessageAsync(
        ArchivedMessage message, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR IGNORE INTO messages(peer_id, peer_kind, message_id, source_name, text, sent_at, album_id)
            VALUES($peer, $kind, $id, $source, $text, $date, $album);
            """;
        command.Parameters.AddWithValue("$peer", message.PeerId);
        command.Parameters.AddWithValue("$kind", message.PeerKind);
        command.Parameters.AddWithValue("$id", message.Id);
        command.Parameters.AddWithValue("$source", message.SourceName);
        command.Parameters.AddWithValue("$text", message.Text);
        command.Parameters.AddWithValue("$date", message.SentAt.ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$album", (object?)message.AlbumId ?? DBNull.Value);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task SaveAttachmentAsync(
        AttachmentRecord attachment, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO attachments(peer_id, peer_kind, message_id, source_name, file_name,
                category, local_path, size, state, attempts, error)
            VALUES($peer, $kind, $message, $source, $name, $category, $path, $size, $state, $attempts, $error)
            ON CONFLICT(peer_kind, peer_id, message_id, file_name) DO UPDATE SET
                local_path=excluded.local_path, size=excluded.size, state=excluded.state,
                attempts=excluded.attempts, error=excluded.error;
            """;
        command.Parameters.AddWithValue("$peer", attachment.PeerId);
        command.Parameters.AddWithValue("$kind", attachment.PeerKind);
        command.Parameters.AddWithValue("$message", attachment.MessageId);
        command.Parameters.AddWithValue("$source", attachment.SourceName);
        command.Parameters.AddWithValue("$name", attachment.FileName);
        command.Parameters.AddWithValue("$category", attachment.Category);
        command.Parameters.AddWithValue("$path", (object?)attachment.LocalPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$size", (object?)attachment.Size ?? DBNull.Value);
        command.Parameters.AddWithValue("$state", attachment.State);
        command.Parameters.AddWithValue("$attempts", attachment.Attempts);
        command.Parameters.AddWithValue("$error", (object?)attachment.Error ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<bool> IsAttachmentCompletedAsync(
        long peerId, string peerKind, long messageId, string fileName,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT EXISTS(
                SELECT 1 FROM attachments
                WHERE peer_id=$peer AND peer_kind=$kind AND message_id=$message AND file_name=$name
                    AND state='completed'
            );
            """;
        command.Parameters.AddWithValue("$peer", peerId);
        command.Parameters.AddWithValue("$kind", peerKind);
        command.Parameters.AddWithValue("$message", messageId);
        command.Parameters.AddWithValue("$name", fileName);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)) != 0;
    }

    public async Task<IReadOnlyList<ArchivedMessage>> SearchMessagesAsync(
        string? search, string? peerKind, DateTimeOffset? from, DateTimeOffset? to,
        string? category = null, string? sourceName = null,
        CancellationToken cancellationToken = default, int limit = 500)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT message_id, peer_id, peer_kind, source_name, text, sent_at, album_id
            FROM messages
            WHERE ($search IS NULL OR text LIKE $pattern ESCAPE '\')
              AND ($kind IS NULL OR peer_kind = $kind)
              AND ($from IS NULL OR sent_at >= $from)
              AND ($to IS NULL OR sent_at <= $to)
              AND ($source IS NULL OR source_name = $source)
              AND ($category IS NULL OR EXISTS (
                    SELECT 1 FROM attachments a
                    WHERE a.peer_id=messages.peer_id AND a.peer_kind=messages.peer_kind
                      AND a.message_id=messages.message_id AND a.category=$category
              ))
            ORDER BY sent_at DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$search", (object?)search ?? DBNull.Value);
        command.Parameters.AddWithValue("$pattern", search is null ? DBNull.Value : $"%{EscapeLike(search)}%");
        command.Parameters.AddWithValue("$kind", (object?)peerKind ?? DBNull.Value);
        command.Parameters.AddWithValue("$from", from?.ToUniversalTime().ToString("O") ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$to", to?.ToUniversalTime().ToString("O") ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$category", (object?)category ?? DBNull.Value);
        command.Parameters.AddWithValue("$source", (object?)sourceName ?? DBNull.Value);
        var result = new List<ArchivedMessage>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new ArchivedMessage(
                reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2),
                reader.GetString(3), reader.GetString(4),
                DateTimeOffset.Parse(reader.GetString(5)), reader.IsDBNull(6) ? null : reader.GetString(6)));
        return result;
    }

    public async Task<IReadOnlyList<AttachmentRecord>> GetAttachmentsAsync(
        CancellationToken cancellationToken = default, int limit = 500)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, peer_id, peer_kind, message_id, source_name, file_name, category,
                local_path, size, state, attempts, error
            FROM attachments ORDER BY id DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);
        var result = new List<AttachmentRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new AttachmentRecord(
                reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetInt64(3),
                reader.GetString(4), reader.GetString(5), reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetInt64(8),
                reader.GetString(9), reader.GetInt32(10),
                reader.IsDBNull(11) ? null : reader.GetString(11)));
        return result;
    }

    public async Task<IReadOnlyList<AttachmentRecord>> GetRecoverableAttachmentsAsync(
        bool includeFailed = false, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, peer_id, peer_kind, message_id, source_name, file_name, category,
                local_path, size, state, attempts, error
            FROM attachments
            WHERE state IN ('pending', 'downloading') OR ($failed=1 AND state='failed')
            ORDER BY id LIMIT 100;
            """;
        command.Parameters.AddWithValue("$failed", includeFailed ? 1 : 0);
        var result = new List<AttachmentRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new AttachmentRecord(
                reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetInt64(3),
                reader.GetString(4), reader.GetString(5), reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetInt64(8),
                reader.GetString(9), reader.GetInt32(10),
                reader.IsDBNull(11) ? null : reader.GetString(11)));
        return result;
    }

    public async Task<ArchiveStatistics> GetStatisticsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM conversations WHERE is_group=0),
                (SELECT COUNT(*) FROM conversations WHERE is_group=1),
                (SELECT COUNT(*) FROM messages),
                (SELECT COUNT(*) FROM attachments WHERE state='completed'),
                (SELECT COALESCE(SUM(size),0) FROM attachments WHERE state='completed');
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return new ArchiveStatistics(reader.GetInt32(0), reader.GetInt32(1),
            reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4));
    }

    public async Task<IReadOnlyList<string>> GetArchiveFilePathsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT local_path, state FROM attachments WHERE local_path IS NOT NULL";
        var paths = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            while (await reader.ReadAsync(cancellationToken))
            {
                paths.Add(reader.GetString(0));
                if (reader.GetString(1) is "pending" or "downloading")
                    paths.Add(reader.GetString(0) + ".partial");
            }
        return paths;
    }

    public async Task ClearArchivedContentAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var delete = connection.CreateCommand();
        delete.CommandText = "DELETE FROM attachments; DELETE FROM messages;";
        await delete.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task BackupDatabaseAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destinationPath))!);
        await using var source = await OpenAsync(cancellationToken);
        await using var destination = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = destinationPath,
            Pooling = false,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString());
        await destination.OpenAsync(cancellationToken);
        source.BackupDatabase(destination);
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
        await pragma.ExecuteNonQueryAsync(cancellationToken);
        return connection;
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    public void Dispose() => SqliteConnection.ClearAllPools();
}
