using System.Collections.Concurrent;
using Avalonia.Threading;
using TL;

namespace TelegramInstantArchive.Core;

public sealed class TelegramMonitor : IAsyncDisposable
{
    private readonly ArchiveStore _store;
    private readonly AppLogger _logger;
    private readonly string _dataDirectory;
    private readonly string _sessionDirectory;
    private readonly ConcurrentDictionary<(string PeerType, long Id), TelegramConversation> _knownChats = new();
    private readonly ConcurrentDictionary<(string PeerType, long Id), ChatBase> _apiChats = new();
    private readonly ConcurrentDictionary<(string Kind, long Peer, long Message, string File), byte> _queuedFiles = new();
    private readonly ConcurrentDictionary<(string Kind, long Peer, long Message, string File), Task> _activeDownloads = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SemaphoreSlim _storageGate = new(1, 1);
    private SemaphoreSlim _downloadSlots;
    private WTelegram.Client? _client;
    private WTelegram.UpdateManager? _updates;
    private ArchiveSettings _settings;
    private volatile bool _connected;

    public event Action<string>? StatusChanged;
    public event Action<string>? Archived;
    public event Action<long, long, int>? ProgressChanged;
    public bool IsConnected => _connected;
    public string? ConnectedAccountName => _client?.User?.ToString();

    public TelegramMonitor(
        ArchiveStore store, AppLogger logger, string dataDirectory,
        ArchiveSettings settings, string? sessionDirectory = null)
    {
        _store = store;
        _logger = logger;
        _dataDirectory = dataDirectory;
        _sessionDirectory = sessionDirectory ?? dataDirectory;
        _settings = settings;
        _downloadSlots = new SemaphoreSlim(Math.Clamp(settings.MaxConcurrentDownloads, 1, 10));
    }

    public async Task ConnectAsync(
        string apiId, string apiHash, Func<string, Task<string?>> prompt,
        CancellationToken cancellationToken = default)
    {
        if (_client is not null)
            return;

        if (!int.TryParse(apiId, out var numericApiId) || numericApiId <= 0 ||
            apiHash.Length < 20)
            throw new ArgumentException("The publisher-provided Telegram app configuration is invalid.");

        StatusChanged?.Invoke("Connecting to Telegram…");
        WTelegram.Client? client = null;
        try
        {
            Directory.CreateDirectory(_sessionDirectory);
            string Config(string what) => what switch
            {
                "api_id" => numericApiId.ToString(),
                "api_hash" => apiHash,
                "session_pathname" => Path.Combine(_sessionDirectory, "telegram.session"),
                "phone_number" or "verification_code" or "password" or "first_name" or "last_name"
                    or "email" or "email_verification_code" =>
                    Dispatcher.UIThread.CheckAccess()
                        ? throw new InvalidOperationException("Telegram login prompts must run off the UI thread.")
                        : prompt(PromptText(what)).GetAwaiter().GetResult()
                          ?? throw new OperationCanceledException("Telegram sign-in was cancelled."),
                _ => null!
            };

            client = new WTelegram.Client(Config);
            _client = client;
            _updates = client.WithUpdateManager(OnUpdate,
                Path.Combine(_sessionDirectory, "telegram-updates.state"));
            await client.LoginUserIfNeeded().WaitAsync(cancellationToken);

            var dialogs = await client.Messages_GetAllDialogs().WaitAsync(cancellationToken);
            dialogs.CollectUsersChats(_updates.Users, _updates.Chats);
            foreach (var dialog in dialogs.dialogs)
            {
                if (dialogs.UserOrChat(dialog) is not ChatBase chat)
                    continue;
                if (!chat.IsActive)
                    continue;
                var kind = chat switch
                {
                    Channel broadcastChannel when broadcastChannel.flags.HasFlag(Channel.Flags.broadcast) => "channel",
                    Channel => "group",
                    Chat => "group",
                    _ => null
                };
                if (kind is null)
                    continue;
                var isGroup = kind == "group";
                var isProtected = chat is Channel protectedChannel &&
                                  protectedChannel.flags.HasFlag(Channel.Flags.noforwards);
                var conversation = new TelegramConversation(
                    chat.ID, kind, chat.Title,
                    chat is Channel { username: { Length: > 0 } username } ? username : null,
                    isGroup, isProtected);
                _knownChats[(GetPeerType(dialog.Peer), chat.ID)] = conversation;
                _apiChats[(GetPeerType(dialog.Peer), chat.ID)] = chat;
            }

            _connected = true;
            StatusChanged?.Invoke($"Connected as {client.User?.ToString() ?? "Telegram user"}");
            await _logger.WriteAsync("Information", "Telegram session connected.");
            await RecoverPendingDownloadsAsync(cancellationToken);
            client = null;
        }
        catch
        {
            if (client is not null)
                await client.DisposeAsync();
            _client = null;
            _updates = null;
            _connected = false;
            throw;
        }
    }

    public async Task<IReadOnlyList<TelegramConversation>> DiscoverConversationsAsync(
        CancellationToken cancellationToken = default)
    {
        var client = _client ?? throw new InvalidOperationException("Connect to Telegram first.");
        var dialogs = await client.Messages_GetAllDialogs().WaitAsync(cancellationToken);
        dialogs.CollectUsersChats(_updates!.Users, _updates.Chats);
        var result = new List<TelegramConversation>();
        foreach (var dialog in dialogs.dialogs)
        {
            if (dialogs.UserOrChat(dialog) is not ChatBase chat)
                continue;
            if (!chat.IsActive)
                continue;
            var kind = chat switch
            {
                Channel broadcastChannel when broadcastChannel.flags.HasFlag(Channel.Flags.broadcast) => "channel",
                Channel => "group",
                Chat => "group",
                _ => null
            };
            if (kind is null)
                continue;
            var isGroup = kind == "group";
            var isProtected = chat is Channel protectedChannel &&
                              protectedChannel.flags.HasFlag(Channel.Flags.noforwards);
            var conversation = new TelegramConversation(
                chat.ID, kind, chat.Title,
                chat is Channel { username: { Length: > 0 } username } ? username : null,
                isGroup, isProtected);
            _knownChats[(GetPeerType(dialog.Peer), chat.ID)] = conversation;
            _apiChats[(GetPeerType(dialog.Peer), chat.ID)] = chat;
            result.Add(conversation);
        }
        return result.OrderBy(chat => chat.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public Task RetryFailedDownloadsAsync(CancellationToken cancellationToken = default)
    {
        if (!_connected)
            throw new InvalidOperationException("Connect to Telegram before retrying failed downloads.");
        return RecoverPendingDownloadsAsync(cancellationToken, includeFailed: true);
    }

    public Task UpdateSettingsAsync(ArchiveSettings settings)
    {
        _settings = settings;
        var replacement = new SemaphoreSlim(Math.Clamp(settings.MaxConcurrentDownloads, 1, 10));
        Interlocked.Exchange(ref _downloadSlots, replacement);
        return Task.CompletedTask;
    }

    private Task OnUpdate(Update update)
    {
        if (update is UpdateNewMessage { message: Message message })
            return ArchiveMessageSafelyAsync(message);
        return Task.CompletedTask;
    }

    private async Task ArchiveMessageSafelyAsync(Message message)
    {
        try
        {
            if (message.ttl_period > 0 ||
                message.flags.HasFlag(Message.Flags.noforwards) ||
                message.media is MessageMediaPhoto { ttl_seconds: > 0 } ||
                message.media is MessageMediaDocument { ttl_seconds: > 0 })
                return;

            var (peerType, peerId) = GetPeerIdentity(message.peer_id);
            var key = (peerType, peerId);
            if (!_knownChats.TryGetValue(key, out var chat))
                return;
            if (chat.IsProtected)
                return;
            var kind = chat.PeerKind;
            var configured = await _store.GetConversationsAsync(kind, _shutdown.Token);
            if (!configured.Any(item => item.PeerId == peerId && item.Enabled))
                return;

            var archivedMessage = new ArchivedMessage(
                message.ID, peerId, kind, chat.Title, message.message ?? string.Empty,
                new DateTimeOffset(DateTime.SpecifyKind(message.date, DateTimeKind.Utc)),
                message.grouped_id == 0 ? null : message.grouped_id.ToString());
            var saved = await _store.SaveMessageAsync(archivedMessage, _shutdown.Token);
            if (saved)
            {
                try
                {
                    await ArchiveFileLayout.WriteMessageAsync(_settings.ArchiveRoot, archivedMessage, _shutdown.Token);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    await _logger.WriteAsync("Warning", "Could not write the message text copy.", exception);
                }
                Archived?.Invoke($"New message archived from {chat.Title}.");
            }
            if (TryGetMedia(message, out var media, out var suggestedName, out var category, out var mimeType))
            {
                var fileName = SafeFileName(suggestedName);
                if (string.IsNullOrWhiteSpace(Path.GetExtension(fileName)))
                    fileName += ExtensionForMime(mimeType);
                if (!await _store.IsAttachmentCompletedAsync(peerId, kind, message.ID, fileName, _shutdown.Token))
                {
                    var target = GetTargetPath(chat, kind, message.ID, category, fileName);
                    if (!IsCategoryEnabled(category))
                    {
                        await _store.SaveAttachmentAsync(new AttachmentRecord(
                            0, peerId, kind, message.ID, chat.Title, fileName, category,
                            null, null, "skipped", 0, "Disabled in attachment preferences."),
                            _shutdown.Token);
                        return;
                    }
                    await _store.SaveAttachmentAsync(new AttachmentRecord(
                        0, peerId, kind, message.ID, chat.Title, fileName, category,
                        target, null, "pending", 0, null), _shutdown.Token);
                    QueueDownload(message, chat, peerId, kind, media, fileName, target, category);
                }
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            await _logger.WriteAsync("Error", "Failed to archive an incoming Telegram message.", exception);
        }
    }

    private async Task DownloadWithRetriesAsync(
        Message message, TelegramConversation chat, long peerId, string kind, object media,
        string fileName, string target, string category)
    {
        var slots = _downloadSlots;
        var slotAcquired = false;
        try
        {
            await slots.WaitAsync(_shutdown.Token);
            slotAcquired = true;
            if (_settings.StorageLimitBytes > 0)
            {
                var statistics = await _store.GetStatisticsAsync(_shutdown.Token);
                if (statistics.Bytes >= _settings.StorageLimitBytes)
                {
                    await _store.SaveAttachmentAsync(new AttachmentRecord(
                        0, peerId, kind, message.ID, chat.Title, fileName,
                        category, null, null, "failed", 0, "Configured storage limit reached."),
                        _shutdown.Token);
                    return;
                }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var partial = target + ".partial";
            var tries = 0;
            Exception? lastError = null;
            while (tries < 3)
            {
                tries++;
                try
                {
                    await _store.SaveAttachmentAsync(new AttachmentRecord(
                        0, peerId, kind, message.ID, chat.Title, fileName, category,
                        target, null, "downloading", tries, null), _shutdown.Token);
                    await using (var stream = new FileStream(
                                     partial, FileMode.Create, FileAccess.Write, FileShare.None,
                                     128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                    {
                        var lastReported = -5;
                        void ReportProgress(long transferred, long totalSize)
                        {
                            _shutdown.Token.ThrowIfCancellationRequested();
                            if (totalSize <= 0)
                                return;
                            var percent = (int)Math.Clamp(transferred * 100 / totalSize, 0, 100);
                            if (percent >= lastReported + 5)
                            {
                                lastReported = percent;
                                ProgressChanged?.Invoke(peerId, message.ID, percent);
                            }
                        }

                        if (media is Document document)
                        {
                            await _client!.DownloadFileAsync(document, stream,
                                progress: ReportProgress);
                        }
                        else if (media is Photo photo)
                        {
                            await _client!.DownloadFileAsync(photo, stream,
                                progress: ReportProgress);
                        }
                    }
                    File.Move(partial, target, true);
                    var size = new FileInfo(target).Length;
                    await _storageGate.WaitAsync(_shutdown.Token);
                    try
                    {
                        if (_settings.StorageLimitBytes > 0 &&
                            (await _store.GetStatisticsAsync(_shutdown.Token)).Bytes + size > _settings.StorageLimitBytes)
                        {
                            File.Delete(target);
                            await _store.SaveAttachmentAsync(new AttachmentRecord(
                                0, peerId, kind, message.ID, chat.Title, fileName, category,
                                null, null, "failed", tries, "Configured storage limit would be exceeded."),
                                _shutdown.Token);
                            return;
                        }
                        await _store.SaveAttachmentAsync(new AttachmentRecord(
                            0, peerId, kind, message.ID, chat.Title, fileName, category,
                            target, size, "completed", tries, null), _shutdown.Token);
                    }
                    finally
                    {
                        _storageGate.Release();
                    }
                    Archived?.Invoke($"Saved {category.ToLowerInvariant()} from {chat.Title}.");
                    return;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    lastError = exception;
                    if (File.Exists(partial))
                        File.Delete(partial);
                    if (tries < 3)
                        await Task.Delay(TimeSpan.FromSeconds(tries * 2), _shutdown.Token);
                }
            }

            await _store.SaveAttachmentAsync(new AttachmentRecord(
                0, peerId, kind, message.ID, chat.Title, fileName, category,
                null, null, "failed", tries, lastError?.Message), _shutdown.Token);
            await _logger.WriteAsync("Error", $"Media download failed for message {message.ID}.", lastError);
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            await _logger.WriteAsync("Error", $"Media processing failed for message {message.ID}.", exception);
        }
        finally
        {
            if (slotAcquired)
            {
                try { slots.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    private async Task RecoverPendingDownloadsAsync(
        CancellationToken cancellationToken, bool includeFailed = false)
    {
        var pending = await _store.GetRecoverableAttachmentsAsync(includeFailed, cancellationToken);
        foreach (var item in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.MessageId is <= 0 or > int.MaxValue)
                continue;

            var peerType = item.PeerKind == "channel" ? "channel-peer" : null;
            ChatBase? apiChat = null;
            if (peerType is not null)
                _apiChats.TryGetValue((peerType, item.PeerId), out apiChat);
            if (apiChat is null)
                _apiChats.TryGetValue(("channel-peer", item.PeerId), out apiChat);
            if (apiChat is null)
                _apiChats.TryGetValue(("group-peer", item.PeerId), out apiChat);
            if (apiChat is null ||
                !_knownChats.TryGetValue((GetPeerTypeForKind(apiChat), item.PeerId), out var chat))
                continue;

            try
            {
                var history = await _client!.Messages_GetHistory(
                    apiChat, offset_id: checked((int)item.MessageId + 1), limit: 1)
                    .WaitAsync(cancellationToken);
                var message = history.Messages.OfType<Message>()
                    .FirstOrDefault(candidate => candidate.ID == item.MessageId);
                if (message is null)
                    continue;

                if (message.ttl_period > 0 ||
                    message.flags.HasFlag(Message.Flags.noforwards) ||
                    message.media is MessageMediaPhoto { ttl_seconds: > 0 } ||
                    message.media is MessageMediaDocument { ttl_seconds: > 0 } ||
                    chat.IsProtected)
                {
                    await _store.SaveAttachmentAsync(item with
                    {
                        State = "skipped",
                        LocalPath = null,
                        Error = "Telegram marks this message as protected or expiring."
                    }, cancellationToken);
                    continue;
                }

                if (TryGetMedia(message, out var media, out _, out var category, out _))
                {
                    if (!IsCategoryEnabled(category))
                    {
                        await _store.SaveAttachmentAsync(item with
                        {
                            State = "skipped",
                            LocalPath = null,
                            Error = "Disabled in attachment preferences."
                        }, cancellationToken);
                        continue;
                    }
                    var target = GetTargetPath(chat, item.PeerKind, item.MessageId, category, item.FileName);
                    QueueDownload(
                        message, chat, item.PeerId, item.PeerKind, media,
                        item.FileName, target, item.Category);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await _logger.WriteAsync(
                    "Warning", $"Could not resume download for message {item.MessageId}.", exception);
            }
        }
    }

    private string GetTargetPath(
        TelegramConversation chat, string kind, long messageId, string category, string fileName) =>
        ArchiveFileLayout.AttachmentPath(_settings.ArchiveRoot, kind, chat.Title, chat.PeerId,
            messageId, category, fileName);

    private static string GetPeerTypeForKind(ChatBase chat) =>
        chat is Channel ? "channel-peer" : "group-peer";

    private bool IsCategoryEnabled(string category) => category switch
    {
        "Images" => _settings.ArchiveImages,
        "Videos" => _settings.ArchiveVideos,
        "Documents" => _settings.ArchiveDocuments,
        "Audio" => _settings.ArchiveAudio,
        _ => _settings.ArchiveOther
    };

    private void QueueDownload(
        Message message, TelegramConversation chat, long peerId, string kind, object media,
        string fileName, string target, string category)
    {
        var key = (kind, peerId, (long)message.ID, fileName);
        if (!_queuedFiles.TryAdd(key, 0))
            return;
        var task = Task.Run(() =>
            RunQueuedDownloadAsync(key, message, chat, peerId, kind, media, fileName, target, category));
        _activeDownloads[key] = task;
        _ = task.ContinueWith(completed =>
        {
            if (completed.Exception is { } exception)
                _ = _logger.WriteAsync("Error", "An archive download task failed unexpectedly.", exception);
            _activeDownloads.TryRemove(key, out _);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task RunQueuedDownloadAsync(
        (string Kind, long Peer, long Message, string File) key,
        Message message, TelegramConversation chat, long peerId, string kind, object media,
        string fileName, string target, string category)
    {
        try
        {
            await DownloadWithRetriesAsync(
                message, chat, peerId, kind, media, fileName, target, category);
        }
        finally
        {
            _queuedFiles.TryRemove(key, out _);
        }
    }

    private static bool TryGetMedia(
        Message message, out object media, out string fileName, out string category, out string mimeType)
    {
        switch (message.media)
        {
            case MessageMediaPhoto { photo: Photo photo }:
                media = photo;
                fileName = $"{photo.id}.jpg";
                category = "Images";
                mimeType = "image/jpeg";
                return true;
            case MessageMediaDocument { document: Document document }:
                media = document;
                fileName = document.Filename ?? $"message-{message.ID}{ExtensionForMime(document.mime_type)}";
                mimeType = document.mime_type ?? string.Empty;
                category = GetCategory(mimeType, fileName);
                return true;
            default:
                media = null!;
                fileName = string.Empty;
                category = string.Empty;
                mimeType = string.Empty;
                return false;
        }
    }

    private static string GetCategory(string mimeType, string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (mimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
            new[] { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic" }.Contains(extension))
            return "Images";
        if (mimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ||
            new[] { ".mp4", ".mov", ".mkv", ".webm", ".avi" }.Contains(extension))
            return "Videos";
        if (mimeType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ||
            new[] { ".mp3", ".m4a", ".ogg", ".opus", ".wav", ".flac" }.Contains(extension))
            return "Audio";
        if (new[] { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".zip", ".7z", ".rar" }
            .Contains(extension) || mimeType == "application/pdf")
            return "Documents";
        return "Other";
    }

    private static (string PeerType, long Id) GetPeerIdentity(Peer peer) => peer switch
    {
        PeerChannel channel => ("channel-peer", channel.channel_id),
        PeerChat group => ("group-peer", group.chat_id),
        _ => ("user-peer", peer.ID)
    };

    private static string GetPeerType(Peer peer) => peer switch
    {
        PeerChannel => "channel-peer",
        PeerChat => "group-peer",
        _ => "user-peer"
    };

    private static string PromptText(string what) => what switch
    {
        "phone_number" => "Enter your Telegram phone number, including country code:",
        "verification_code" => "Enter the Telegram login code:",
        "password" => "Enter your Telegram two-step verification password:",
        "first_name" => "Enter your first name to finish Telegram registration:",
        "last_name" => "Enter your last name to finish Telegram registration:",
        "email" => "Enter an email address if Telegram requests one:",
        "email_verification_code" => "Enter the email verification code:",
        _ => $"Telegram requires {what}:"
    };

    private static string SafePathSegment(string value)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var cleaned = new string(value.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "Telegram conversation" : cleaned[..Math.Min(120, cleaned.Length)];
    }

    private static string SafeFileName(string value)
    {
        var name = Path.GetFileName(value);
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var cleaned = new string(name.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "telegram-file" : cleaned[..Math.Min(180, cleaned.Length)];
    }

    private static string ExtensionForMime(string? mimeType)
    {
        if (string.IsNullOrWhiteSpace(mimeType))
            return string.Empty;
        return mimeType.ToLowerInvariant() switch
        {
            "application/pdf" => ".pdf",
            "application/zip" or "application/x-zip-compressed" => ".zip",
            "image/jpeg" => ".jpg",
            "image/png" => ".png",
            "image/gif" => ".gif",
            "video/mp4" => ".mp4",
            "audio/mpeg" => ".mp3",
            "audio/ogg" => ".ogg",
            _ => string.Empty
        };
    }

    public async ValueTask DisposeAsync()
    {
        _shutdown.Cancel();
        _connected = false;
        if (_client is not null)
        {
            await _client.DisposeAsync();
            _client = null;
        }
        var activeDownloads = _activeDownloads.Values.ToArray();
        if (activeDownloads.Length > 0)
            await Task.WhenAll(activeDownloads);
        _downloadSlots.Dispose();
        _storageGate.Dispose();
        _shutdown.Dispose();
    }
}
