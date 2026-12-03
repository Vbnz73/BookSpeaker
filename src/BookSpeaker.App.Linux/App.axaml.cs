using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using BookSpeaker.App.Linux.ViewModels;
using BookSpeaker.App.Linux.Views;
using BookSpeaker.Core.Storage;
using BookSpeaker.Formats.Loaders;
using BookSpeaker.Speech;
using BookSpeaker.Speech.Linux;

namespace BookSpeaker.App.Linux;

public partial class App : Application
{
    private LinuxMainViewModel? _mainViewModel;
    private IDiagnosticLogger? _logger;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var paths = new AppPaths();
            _logger = new DiagnosticLogger(paths);
            _logger.Info("Запуск BookSpeaker (Linux Native).");

            var settingsStore = new JsonSettingsStore(paths, _logger);
            var bookLoader = CompositeBookLoader.CreateDefault();
            var speechEngine = new LinuxSpeechEngine(_logger);
            var playbackController = new SpeechPlaybackController(speechEngine, _logger);

            var startupFilePath = desktop.Args?
                .FirstOrDefault(arg => !string.IsNullOrWhiteSpace(arg) && !arg.StartsWith('-') && File.Exists(arg));

            _mainViewModel = new LinuxMainViewModel(
                bookLoader,
                speechEngine,
                playbackController,
                settingsStore,
                paths,
                _logger,
                ApplyThemeVariant,
                startupFilePath);

            var mainWindow = new MainWindow(_mainViewModel);
            desktop.MainWindow = mainWindow;
            desktop.ShutdownRequested += (_, _) =>
            {
                _mainViewModel?.Dispose();
                _logger?.Info("Завершение работы BookSpeaker (Linux Native).");
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void ApplyThemeVariant(bool isDark)
    {
        RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light;
    }
}
