using System.Globalization;

namespace TelegramInstantArchive.Core;

public sealed record TelegramApiCredentials(string ApiId, string ApiHash)
{
    public static bool TryCreate(string? apiId, string? apiHash, out TelegramApiCredentials? credentials)
    {
        apiId = apiId?.Trim();
        apiHash = apiHash?.Trim();
        if (int.TryParse(apiId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numericApiId) &&
            numericApiId > 0 && !string.IsNullOrWhiteSpace(apiHash) && apiHash.Length >= 20)
        {
            credentials = new TelegramApiCredentials(numericApiId.ToString(CultureInfo.InvariantCulture), apiHash);
            return true;
        }

        credentials = null;
        return false;
    }

    public static bool TryLoad(out TelegramApiCredentials? credentials, out string error) =>
        TryLoad(out credentials, out error, null);

    internal static bool TryLoad(
        out TelegramApiCredentials? credentials,
        out string error,
        string? dotenvPath) =>
        TryLoad(out credentials, out error, dotenvPath, Environment.GetEnvironmentVariable);

    internal static bool TryLoad(
        out TelegramApiCredentials? credentials,
        out string error,
        string? dotenvPath,
        Func<string, string?> environmentReader)
    {
        var environmentApiId = environmentReader("TELEGRAM_API_ID");
        var environmentApiHash = environmentReader("TELEGRAM_API_HASH");
        if (TryCreate(environmentApiId, environmentApiHash, out credentials))
        {
            error = string.Empty;
            return true;
        }

        if (!TryLoadDotEnv(dotenvPath, out var dotenvValues, out error))
        {
            credentials = null;
            return false;
        }

        var apiId = environmentApiId;
        var apiHash = environmentApiHash;
        if (string.IsNullOrWhiteSpace(apiId))
            dotenvValues.TryGetValue("TELEGRAM_API_ID", out apiId);
        if (string.IsNullOrWhiteSpace(apiHash))
            dotenvValues.TryGetValue("TELEGRAM_API_HASH", out apiHash);

        if (TryCreate(apiId, apiHash, out credentials))
        {
            error = string.Empty;
            return true;
        }

        credentials = null;
        error = "Telegram API credentials are not configured or are invalid.";
        return false;
    }

    private static bool TryLoadDotEnv(
        string? path,
        out Dictionary<string, string> values,
        out string error)
    {
        values = new Dictionary<string, string>(StringComparer.Ordinal);
        error = string.Empty;
        path ??= FindDotEnvPath();
        if (path is null)
            return true;

        try
        {
            foreach (var rawLine in File.ReadLines(path))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                    continue;

                if (line.StartsWith("export ", StringComparison.Ordinal))
                    line = line["export ".Length..].TrimStart();

                var separator = line.IndexOf('=');
                if (separator <= 0)
                    continue;

                var name = line[..separator].Trim();
                if (name is not ("TELEGRAM_API_ID" or "TELEGRAM_API_HASH"))
                    continue;

                var value = line[(separator + 1)..].Trim();
                if (value.Length >= 2 &&
                    ((value[0] == '"' && value[^1] == '"') ||
                     (value[0] == '\'' && value[^1] == '\'')))
                    value = value[1..^1];

                values.TryAdd(name, value);
            }
        }
        catch (IOException exception)
        {
            error = $"Could not read Telegram configuration file '{path}': {exception.Message}";
            return false;
        }
        catch (UnauthorizedAccessException exception)
        {
            error = $"Could not read Telegram configuration file '{path}': {exception.Message}";
            return false;
        }

        return true;
    }

    private static string? FindDotEnvPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var path = Path.Combine(directory.FullName, ".env");
            if (File.Exists(path))
                return path;

            if (File.Exists(Path.Combine(directory.FullName, "TelegramInstantArchive.sln")) ||
                File.Exists(Path.Combine(directory.FullName, ".gitignore")))
                break;

            directory = directory.Parent;
        }

        var currentDirectoryPath = Path.Combine(Environment.CurrentDirectory, ".env");
        return File.Exists(currentDirectoryPath) ? currentDirectoryPath : null;
    }
}
