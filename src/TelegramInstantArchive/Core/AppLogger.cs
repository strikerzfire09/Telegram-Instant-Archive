namespace TelegramInstantArchive.Core;

public sealed class AppLogger
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AppLogger(string dataDirectory) =>
        _path = Path.Combine(dataDirectory, "diagnostics.log");

    public async Task WriteAsync(string level, string message, Exception? exception = null)
    {
        var line = $"{DateTimeOffset.UtcNow:O} [{level}] {message}" +
                   (exception is null ? string.Empty : $" | {exception}");
        await _gate.WaitAsync();
        try
        {
            await File.AppendAllTextAsync(_path, line + Environment.NewLine);
        }
        finally
        {
            _gate.Release();
        }
    }
}
