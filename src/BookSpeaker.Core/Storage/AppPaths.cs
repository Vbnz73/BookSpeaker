namespace BookSpeaker.Core.Storage;

/// <summary>
/// Расположение настроек и диагностических логов приложения (%LocalAppData%\BookSpeaker\).
/// </summary>
public sealed class AppPaths
{
    public AppPaths(string? rootDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            RootDirectory = Path.Combine(localAppData, "BookSpeaker");
        }
        else
        {
            RootDirectory = rootDirectory;
        }

        SettingsFilePath = Path.Combine(RootDirectory, "settings.json");
        LogsDirectory = Path.Combine(RootDirectory, "logs");
    }

    public string RootDirectory { get; }
    public string SettingsFilePath { get; }
    public string LogsDirectory { get; }

    public string GetCurrentLogFilePath() =>
        Path.Combine(LogsDirectory, $"bookspeaker-{DateTime.UtcNow:yyyyMMdd}.log");
}
