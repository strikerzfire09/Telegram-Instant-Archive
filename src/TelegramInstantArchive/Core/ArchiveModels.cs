namespace TelegramInstantArchive.Core;

public sealed record ConversationRecord(
    long PeerId,
    string PeerKind,
    string Title,
    string? Username,
    bool IsGroup,
    bool Enabled,
    string? LatestMessage);

public sealed record ArchivedMessage(
    long Id,
    long PeerId,
    string PeerKind,
    string SourceName,
    string Text,
    DateTimeOffset SentAt,
    string? AlbumId);

public sealed record AttachmentRecord(
    long Id,
    long PeerId,
    string PeerKind,
    long MessageId,
    string SourceName,
    string FileName,
    string Category,
    string? LocalPath,
    long? Size,
    string State,
    int Attempts,
    string? Error);

public sealed record ArchiveStatistics(
    int Channels,
    int Groups,
    long Messages,
    long Files,
    long Bytes);

public sealed record TelegramConversation(
    long PeerId,
    string PeerKind,
    string Title,
    string? Username,
    bool IsGroup,
    bool IsProtected = false);

public sealed record ArchiveSettings(
    string ArchiveRoot,
    int MaxConcurrentDownloads,
    bool NotificationsEnabled,
    bool StartMonitoringOnLaunch,
    bool StartWithWindows,
    long StorageLimitBytes)
{
    public bool ArchiveImages { get; init; } = true;
    public bool ArchiveVideos { get; init; } = true;
    public bool ArchiveDocuments { get; init; } = true;
    public bool ArchiveAudio { get; init; } = true;
    public bool ArchiveOther { get; init; } = true;
    public bool BackupDatabase { get; init; }
    public string ThemeMode { get; init; } = "Dark";
    public string AccentColor { get; init; } = "Blue";
    public bool AppearanceOnboardingComplete { get; init; }
    public int RefreshIntervalSeconds { get; init; } = 30;

    public static ArchiveSettings Default(string localDataDirectory) => new(
        Path.Combine(AppContext.BaseDirectory, "archived"),
        3,
        true,
        false,
        false,
        0);
}
