using System.Windows;
using System.Windows.Threading;
using BookSpeaker.App.Services;
using BookSpeaker.App.ViewModels;
using BookSpeaker.App.Views;
using BookSpeaker.Core.Speech;
using BookSpeaker.Core.Storage;
using BookSpeaker.Formats;
using BookSpeaker.Formats.Loaders;
using BookSpeaker.Speech;

namespace BookSpeaker.App;

public partial class App : Application
{
    private MainViewModel? _mainViewModel;
    private IDiagnosticLogger? _logger;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        EncodingRegistration.EnsureRegistered();

        var paths = new AppPaths();
        _logger = new DiagnosticLogger(paths);
        _logger.Info("Запуск BookSpeaker в режиме x64.");

        SetupExceptionHandlers();

        var settingsStore = new JsonSettingsStore(paths, _logger);
        var bookLoader = CompositeBookLoader.CreateDefault();
        var dispatcherService = new WpfDispatcherService(Dispatcher);
        var dialogService = new WpfDialogService();
        var themeService = new WpfThemeService();

        var speechEngines = new List<ISpeechEngine>();
        string? sapiInitError = null;
        string? speechInitError = null;

        try
        {
            var sapiEngine = new ComSapiSpeechEngine(_logger);
            speechEngines.Add(sapiEngine);
            _logger.Info("Initialized the native x64 COM SAPI5 engine.");
        }
        catch (Exception comEx)
        {
            _logger.Warning($"COM SAPI.SpVoice could not be initialized ({comEx.Message}); trying System.Speech.");
            try
            {
                speechEngines.Add(new SapiSpeechEngine());
                _logger.Info("Initialized the fallback System.Speech engine.");
            }
            catch (Exception fallbackEx)
            {
                sapiInitError = $"SAPI5 initialization failed (COM: {comEx.Message}; System.Speech: {fallbackEx.Message})";
                _logger.Error(sapiInitError, fallbackEx);
            }
        }

        try
        {
            var piperEngine = PiperSpeechEngine.TryCreateDefault(paths, _logger);
            if (piperEngine is not null)
            {
                speechEngines.Add(piperEngine);
                _logger.Info("Initialized the bundled Piper engine with Mari and Dedok voices.");
            }
        }
        catch (Exception ex)
        {
            _logger.Error($"Piper engine initialization failed: {ex.Message}", ex);
        }

        ISpeechEngine? speechEngine = null;
        ISpeechPlaybackController? playbackController = null;

        if (speechEngines.Count > 0)
        {
            speechEngine = new CompositeSpeechEngine(speechEngines, _logger);
            playbackController = new SpeechPlaybackController(speechEngine, _logger);
        }
        else
        {
            speechInitError = sapiInitError
                ?? "Не найден речевой движок. Установите Piper runtime или голос SAPI5, затем перезапустите BookSpeaker.";
        }

        _mainViewModel = new MainViewModel(
            bookLoader,
            speechEngine,
            playbackController,
            settingsStore,
            paths,
            _logger,
            dispatcherService,
            dialogService,
            themeService,
            speechInitError);

        var mainWindow = new MainWindow(_mainViewModel);
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mainViewModel?.Dispose();
        _logger?.Info("Завершение работы BookSpeaker.");
        base.OnExit(e);
    }

    private void SetupExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _logger?.Error("Необработанная ошибка UI-потока.", e.Exception);
        MessageBox.Show(
            $"Произошла ошибка в интерфейсе приложения:\n{e.Exception.Message}\n\nПодробности записаны в диагностический лог.",
            "BookSpeaker — Ошибка",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            _logger?.Error("Критическая необработанная ошибка домена приложения.", ex);
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        _logger?.Error("Ненаблюдаемая ошибка фоновой задачи.", e.Exception);
        e.SetObserved();
    }
}
