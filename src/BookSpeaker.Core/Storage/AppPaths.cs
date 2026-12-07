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
        BookmarksFilePath = Path.Combine(RootDirectory, "bookmarks.json");
        PiperRuntimeDirectory = Path.Combine(RootDirectory, "piper-runtime");
        PiperPythonExecutablePath = Path.Combine(PiperRuntimeDirectory, "python.exe");
        PiperVoicesDirectory = Path.Combine(RootDirectory, "piper-voices");
        PiperVoicesJsonPath = Path.Combine(PiperVoicesDirectory, "voices.json");
        PiperDictionariesDirectory = Path.Combine(RootDirectory, "piper-dictionaries");
        PiperUserDictionaryFilePath = Path.Combine(PiperDictionariesDirectory, "user.txt");
        PiperEspeakDataDirectory = Path.Combine(PiperRuntimeDirectory, "espeak-ng-data");
        PiperSileroAssetsDirectory = Path.Combine(PiperRuntimeDirectory, "assets", "silero");
        LogsDirectory = Path.Combine(RootDirectory, "logs");
    }

    public string RootDirectory { get; }
    public string SettingsFilePath { get; }
    public string BookmarksFilePath { get; }
    public string PiperRuntimeDirectory { get; }
    public string PiperPythonExecutablePath { get; }
    public string PiperVoicesDirectory { get; }
    public string PiperVoicesJsonPath { get; }
    public string PiperDictionariesDirectory { get; }
    public string PiperUserDictionaryFilePath { get; }
    public string PiperEspeakDataDirectory { get; }
    public string PiperSileroAssetsDirectory { get; }
    public string LogsDirectory { get; }

    public string GetCurrentLogFilePath() =>
        Path.Combine(LogsDirectory, $"bookspeaker-{DateTime.UtcNow:yyyyMMdd}.log");
}
