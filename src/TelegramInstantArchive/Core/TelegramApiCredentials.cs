namespace TelegramInstantArchive.Core;

public sealed record TelegramApiCredentials(string ApiId, string ApiHash)
{
    public static bool TryLoad(out TelegramApiCredentials? credentials, out string error) =>
        TryLoad(out credentials, out error, null);

    internal static bool TryLoad(
        out TelegramApiCredentials? credentials,
        out string error,
        string? dotenvPath)
    {
        if (!TryLoadDotEnv(dotenvPath, out error))
        {
            credentials = null;
            return false;
        }

        var apiId = Environment.GetEnvironmentVariable("TELEGRAM_API_ID")?.Trim();
        var apiHash = Environment.GetEnvironmentVariable("TELEGRAM_API_HASH")?.Trim();
        if (int.TryParse(apiId, out var numericApiId) && numericApiId > 0 &&
            !string.IsNullOrWhiteSpace(apiHash) && apiHash.Length >= 20)
        {
            credentials = new TelegramApiCredentials(numericApiId.ToString(), apiHash);
            error = string.Empty;
            return true;
        }

        credentials = null;
        error = "Telegram sign-in is not configured in this app build. The app publisher must provision its Telegram API credentials.";
        return false;
    }

    private static bool TryLoadDotEnv(string? path, out string error)
    {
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
                if (name is not ("TELEGRAM_API_ID" or "TELEGRAM_API_HASH") ||
                    !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name)))
                    continue;

                var value = line[(separator + 1)..].Trim();
                if (value.Length >= 2 &&
                    ((value[0] == '"' && value[^1] == '"') ||
                     (value[0] == '\'' && value[^1] == '\'')))
                    value = value[1..^1];

                Environment.SetEnvironmentVariable(name, value);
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
