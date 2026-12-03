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
        _logger.Info($"Запуск BookSpeaker. Разрядность процесса: {(Environment.Is64BitProcess ? "x64" : "x86")}.");

        SetupExceptionHandlers();

        var settingsStore = new JsonSettingsStore(paths, _logger);
        var bookLoader = CompositeBookLoader.CreateDefault();
        var dispatcherService = new WpfDispatcherService(Dispatcher);
        var dialogService = new WpfDialogService();
        var themeService = new WpfThemeService();

        ISpeechEngine? x64Engine = null;
        ISpeechEngine? x86Engine = null;
        string? x64InitError = null;
        string x86BridgeStatus;

        try
        {
            x64Engine = new ComSapiSpeechEngine(_logger);
            _logger.Info("Инициализирован x64-движок речи через COM SAPI.SpVoice (поддержка Silero TTS SAPI5, Microsoft, RHVoice).");
        }
        catch (Exception comEx)
        {
            _logger.Warning($"COM SAPI.SpVoice (x64) не удалось инициализировать ({comEx.Message}). Пробуем запасной System.Speech.");
            try
            {
                x64Engine = new SapiSpeechEngine();
                _logger.Info("Инициализирован запасной x64-движок речи System.Speech.");
            }
            catch (Exception fallbackEx)
            {
                x64InitError = $"Ошибка инициализации x64 SAPI5 (COM: {comEx.Message}; System.Speech: {fallbackEx.Message})";
                _logger.Error(x64InitError, fallbackEx);
            }
        }

        var x86HostPath = X86SpeechHostLocator.FindHostExecutable();
        if (string.IsNullOrWhiteSpace(x86HostPath))
        {
            x86BridgeStatus = "Не найден файл BookSpeaker.SpeechHost.x86.exe (соберите решение BookSpeaker.sln для поддержки 32-разрядных голосов).";
            _logger.Warning(x86BridgeStatus);
        }
        else
        {
            try
            {
                x86Engine = new X86SpeechEngineClient(x86HostPath, _logger);
                x86BridgeStatus = $"Активен ({x86HostPath})";
            }
            catch (Exception ex)
            {
                x86BridgeStatus = $"Ошибка запуска x86-посредника: {ex.Message}";
                _logger.Error(x86BridgeStatus, ex);
                x86Engine = null;
            }
        }

        ISpeechEngine? speechEngine = null;
        ISpeechPlaybackController? playbackController = null;
        string? speechInitError = null;

        if (x64Engine is not null || x86Engine is not null)
        {
            speechEngine = new CompositeSpeechEngine(x64Engine, x86Engine, _logger);
            playbackController = new SpeechPlaybackController(speechEngine, _logger);
        }
        else
        {
            speechInitError = x64InitError ?? "Не удалось инициализировать ни x64, ни x86 SAPI5-синтезатор речи.";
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
            speechInitError,
            x86BridgeStatus);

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
