using System.Text.Json;
using System.Text.Json.Serialization;

namespace TelegramInstantArchive.Core;

public sealed class LocalSettings
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public LocalSettings(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        _path = Path.Combine(dataDirectory, "settings.json");
    }

    public async Task<ArchiveSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(_path))
                return ArchiveSettings.Default(Path.GetDirectoryName(_path)!);
            await using var stream = File.OpenRead(_path);
            var settings = await JsonSerializer.DeserializeAsync<ArchiveSettings>(stream, JsonOptions, cancellationToken)
                ?? ArchiveSettings.Default(Path.GetDirectoryName(_path)!);
            return settings with { ArchiveRoot = ArchiveFileLayout.Root };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(ArchiveSettings settings, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var temp = _path + ".tmp";
            await using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, cancellationToken);
            File.Move(temp, _path, true);
        }
        finally
        {
            _gate.Release();
        }
    }
}
