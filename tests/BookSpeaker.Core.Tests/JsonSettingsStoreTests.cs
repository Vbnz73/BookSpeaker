using BookSpeaker.Core.Models;
using BookSpeaker.Core.Storage;
using Xunit;

namespace BookSpeaker.Core.Tests;

public sealed class JsonSettingsStoreTests : IDisposable
{
    private readonly string _tempDir;

    public JsonSettingsStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"BookSpeakerTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task LoadAsync_WhenFileDoesNotExist_ReturnsDefaultSettings()
    {
        var paths = new AppPaths(_tempDir);
        var store = new JsonSettingsStore(paths);

        var result = await store.LoadAsync();

        Assert.False(result.WasCorrupted);
        Assert.Equal(0, result.Settings.SpeechRate);
        Assert.Equal(100, result.Settings.Volume);
    }

    [Fact]
    public async Task SaveAndLoadAsync_PreservesSettingsAndReadingPositions()
    {
        var paths = new AppPaths(_tempDir);
        var store = new JsonSettingsStore(paths);

        var settings = new AppSettings
        {
            SelectedVoiceName = "RHVoice Elena",
            SpeechRate = 3,
            Volume = 85,
            LastBookPath = @"C:\Books\example.fb2",
            LastBlockIndex = 42,
            WindowWidth = 1280,
            WindowHeight = 800,
            IsWindowMaximized = true,
            ReadingFontSize = 21.0,
            Theme = "Dark"
        };
        settings.BookPositions["KEY1"] = new ReadingPosition
        {
            SourcePath = @"C:\Books\example.fb2",
            BlockIndex = 42,
            TotalBlocks = 100,
            BlockTextHash = "ABCDEF"
        };

        await store.SaveAsync(settings);
        var loaded = await store.LoadAsync();

        Assert.False(loaded.WasCorrupted);
        Assert.Equal("RHVoice Elena", loaded.Settings.SelectedVoiceName);
        Assert.Equal(3, loaded.Settings.SpeechRate);
        Assert.Equal(85, loaded.Settings.Volume);
        Assert.Equal(@"C:\Books\example.fb2", loaded.Settings.LastBookPath);
        Assert.Equal(42, loaded.Settings.LastBlockIndex);
        Assert.Equal(1280, loaded.Settings.WindowWidth);
        Assert.True(loaded.Settings.IsWindowMaximized);
        Assert.Equal(21.0, loaded.Settings.ReadingFontSize);
        Assert.Equal("Dark", loaded.Settings.Theme);
        Assert.True(loaded.Settings.BookPositions.ContainsKey("KEY1"));
        Assert.Equal(42, loaded.Settings.BookPositions["KEY1"].BlockIndex);

        // Временных .tmp файлов после атомарной записи не должно оставаться.
        var leftoverTemps = Directory.GetFiles(_tempDir, "*.tmp");
        Assert.Empty(leftoverTemps);
    }

    [Fact]
    public async Task LoadAsync_WhenSettingsCorrupted_RecoversGracefullyAndBacksUpFile()
    {
        var paths = new AppPaths(_tempDir);
        await File.WriteAllTextAsync(paths.SettingsFilePath, "{ это битый json !!!");

        var store = new JsonSettingsStore(paths);
        var result = await store.LoadAsync();

        Assert.True(result.WasCorrupted);
        Assert.NotNull(result.WarningMessage);
        Assert.Equal(100, result.Settings.Volume);

        var backups = Directory.GetFiles(_tempDir, "settings.corrupted.*.json");
        Assert.Single(backups);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Игнорируем очистку временной папки.
        }
    }
}
