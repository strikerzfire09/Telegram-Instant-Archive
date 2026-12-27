using TelegramInstantArchive.Core;
using Xunit;

namespace TelegramInstantArchive.Tests;

public sealed class TelegramApiCredentialsTests
{
    [Fact]
    public void MissingPublisherConfigurationIsReported()
    {
        var oldApiId = Environment.GetEnvironmentVariable("TELEGRAM_API_ID");
        var oldApiHash = Environment.GetEnvironmentVariable("TELEGRAM_API_HASH");
        try
        {
            Environment.SetEnvironmentVariable("TELEGRAM_API_ID", null);
            Environment.SetEnvironmentVariable("TELEGRAM_API_HASH", null);

            Assert.False(TelegramApiCredentials.TryLoad(out var credentials, out var error));
            Assert.Null(credentials);
            Assert.Contains("publisher", error, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TELEGRAM_API_ID", oldApiId);
            Environment.SetEnvironmentVariable("TELEGRAM_API_HASH", oldApiHash);
        }
    }

    [Fact]
    public void PublisherConfigurationLoadsWithoutUserInput()
    {
        var oldApiId = Environment.GetEnvironmentVariable("TELEGRAM_API_ID");
        var oldApiHash = Environment.GetEnvironmentVariable("TELEGRAM_API_HASH");
        try
        {
            Environment.SetEnvironmentVariable("TELEGRAM_API_ID", "12345");
            Environment.SetEnvironmentVariable("TELEGRAM_API_HASH", "01234567890123456789");

            Assert.True(TelegramApiCredentials.TryLoad(out var credentials, out var error));
            Assert.Equal(new TelegramApiCredentials("12345", "01234567890123456789"), credentials);
            Assert.Empty(error);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TELEGRAM_API_ID", oldApiId);
            Environment.SetEnvironmentVariable("TELEGRAM_API_HASH", oldApiHash);
        }
    }

    [Fact]
    public void PublisherConfigurationLoadsFromDotEnvFile()
    {
        var oldApiId = Environment.GetEnvironmentVariable("TELEGRAM_API_ID");
        var oldApiHash = Environment.GetEnvironmentVariable("TELEGRAM_API_HASH");
        var dotenvPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.env");
        try
        {
            Environment.SetEnvironmentVariable("TELEGRAM_API_ID", null);
            Environment.SetEnvironmentVariable("TELEGRAM_API_HASH", null);
            File.WriteAllText(dotenvPath,
                "TELEGRAM_API_ID=\"12345\"\nTELEGRAM_API_HASH='01234567890123456789'\n");

            Assert.True(TelegramApiCredentials.TryLoad(out var credentials, out var error, dotenvPath));
            Assert.Equal(new TelegramApiCredentials("12345", "01234567890123456789"), credentials);
            Assert.Empty(error);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TELEGRAM_API_ID", oldApiId);
            Environment.SetEnvironmentVariable("TELEGRAM_API_HASH", oldApiHash);
            File.Delete(dotenvPath);
        }
    }
}
