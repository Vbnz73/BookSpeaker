using System.Collections.ObjectModel;
using System.Reflection;
using Avalonia.Threading;
using BookSpeaker.Core.Formats;
using BookSpeaker.Core.Models;
using BookSpeaker.Core.Services;
using BookSpeaker.Core.Speech;
using BookSpeaker.Core.Storage;
using BookSpeaker.Formats;
using BookSpeaker.Speech;
using BookSpeaker.Speech.Linux;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BookSpeaker.App.Linux.ViewModels;

public interface ILinuxDialogHost
{
    Task<string?> ShowOpenBookDialogAsync();
    Task<ArchiveBookEntry?> ShowArchiveEntryPickerAsync(string archivePath, IReadOnlyList<ArchiveBookEntry> entries);
    Task<EncodingOption?> ShowEncodingPickerAsync(string filePath, IReadOnlyList<EncodingOption> encodings);
    Task ShowDiagnosticsAsync(string reportText);
    Task ShowMessageAsync(string title, string message);
}

public sealed class LinuxMainViewModel : ObservableObject, IDisposable
{
    private readonly IBookLoader _bookLoader;
    private readonly LinuxSpeechEngine _speechEngine;
    private readonly ISpeechPlaybackController _playbackController;
    private readonly ISettingsStore _settingsStore;
    private readonly AppPaths _paths;
    private readonly IDiagnosticLogger _logger;
    private readonly Action<bool> _applyTheme;
    private readonly string? _startupFilePath;

    private ILinuxDialogHost? _dialogHost;
    private AppSettings _settings = new();
    private BookDocument? _currentDocument;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _saveSettingsCts;
    private bool _isInitializing;
    private bool _isUpdatingSelectionInternally;
    private bool _disposed;

    private string _bookTitle = "Книга не открыта";
    private string _bookAuthors = string.Empty;
    private string _bookSourceSummary = "Откройте файл .fb2, .fb2.zip или .txt либо перетащите его в окно";
    private BookBlockItemViewModel? _selectedBlock;
    private BookChapter? _selectedChapter;
    private int _activeBlockIndex = -1;
    private VoiceDescriptor? _selectedVoice;
    private int _speechRate;
    private int _volume = 100;
    private double _readingFontSize = 16.0;
    private bool _isDarkTheme;
    private PlaybackState _playbackState = PlaybackState.Idle;
    private string _statusText = "Готово к работе. Откройте книгу для чтения.";
    private double _progressPercent;
    private string _progressText = "Позиция в тексте: 0%";
    private bool _isLoading;
    private string? _bannerMessage;

    public LinuxMainViewModel(
        IBookLoader bookLoader,
        LinuxSpeechEngine speechEngine,
        ISpeechPlaybackController playbackController,
        ISettingsStore settingsStore,
        AppPaths paths,
        IDiagnosticLogger logger,
        Action<bool> applyTheme,
        string? startupFilePath = null)
    {
        _bookLoader = bookLoader;
        _speechEngine = speechEngine;
        _playbackController = playbackController;
        _settingsStore = settingsStore;
        _paths = paths;
        _logger = logger;
        _applyTheme = applyTheme;
        _startupFilePath = startupFilePath;

        Blocks = new ObservableCollection<BookBlockItemViewModel>();
        Chapters = new ObservableCollection<BookChapter>();
        Voices = new ObservableCollection<VoiceDescriptor>();

        OpenFileCommand = new AsyncRelayCommand(OpenFileAsync);
        CancelLoadingCommand = new RelayCommand(CancelLoading, () => IsLoading);
        PlayCommand = new RelayCommand(ExecutePlay, CanPlay);
        PlayFromSelectedCommand = new RelayCommand(ExecutePlayFromSelected, CanPlayFromSelected);
        PauseOrResumeCommand = new RelayCommand(ExecutePauseOrResume, CanPauseOrResume);
        TogglePlayPauseShortcutCommand = new RelayCommand(ExecuteTogglePlayPauseShortcut, () => HasBook && CanUseSpeech);
        StopCommand = new RelayCommand(ExecuteStop, CanStop);
        PreviousBlockCommand = new RelayCommand(ExecutePreviousBlock, CanNavigateBlocks);
        NextBlockCommand = new RelayCommand(ExecuteNextBlock, CanNavigateBlocks);
        SpeakTestPhraseCommand = new AsyncRelayCommand(ExecuteSpeakTestPhraseAsync, () => CanUseSpeech);
        ShowDiagnosticsCommand = new AsyncRelayCommand(ExecuteShowDiagnosticsAsync);
        RefreshVoicesCommand = new RelayCommand(ExecuteRefreshVoices);
        ToggleThemeCommand = new RelayCommand(ExecuteToggleTheme);
        IncreaseFontSizeCommand = new RelayCommand(() => AdjustFontSize(1));
        DecreaseFontSizeCommand = new RelayCommand(() => AdjustFontSize(-1));
        ResetFontSizeCommand = new RelayCommand(() => ReadingFontSize = 16.0);

        _playbackController.StateChanged += OnPlaybackStateChanged;
        _playbackController.CurrentBlockChanged += OnControllerBlockChanged;
    }

    public event EventHandler<int>? ScrollToBlockRequested;

    public ObservableCollection<BookBlockItemViewModel> Blocks { get; }
    public ObservableCollection<BookChapter> Chapters { get; }
    public ObservableCollection<VoiceDescriptor> Voices { get; }

    public IAsyncRelayCommand OpenFileCommand { get; }
    public IRelayCommand CancelLoadingCommand { get; }
    public IRelayCommand PlayCommand { get; }
    public IRelayCommand PlayFromSelectedCommand { get; }
    public IRelayCommand PauseOrResumeCommand { get; }
    public IRelayCommand TogglePlayPauseShortcutCommand { get; }
    public IRelayCommand StopCommand { get; }
    public IRelayCommand PreviousBlockCommand { get; }
    public IRelayCommand NextBlockCommand { get; }
    public IAsyncRelayCommand SpeakTestPhraseCommand { get; }
    public IAsyncRelayCommand ShowDiagnosticsCommand { get; }
    public IRelayCommand RefreshVoicesCommand { get; }
    public IRelayCommand ToggleThemeCommand { get; }
    public IRelayCommand IncreaseFontSizeCommand { get; }
    public IRelayCommand DecreaseFontSizeCommand { get; }
    public IRelayCommand ResetFontSizeCommand { get; }

    public AppSettings CurrentSettings => _settings;
    public bool HasBook => _currentDocument is not null && Blocks.Count > 0;
    public bool HasChapters => Chapters.Count > 0;
    public bool HasVoices => Voices.Count > 0;
    public bool CanUseSpeech => Voices.Count > 0 && SelectedVoice is not null;
    public bool HasBanner => !string.IsNullOrWhiteSpace(BannerMessage);
    public bool HasBookAuthors => !string.IsNullOrWhiteSpace(BookAuthors);

    public string BookTitle
    {
        get => _bookTitle;
        private set => SetProperty(ref _bookTitle, value);
    }

    public string BookAuthors
    {
        get => _bookAuthors;
        private set
        {
            if (SetProperty(ref _bookAuthors, value))
            {
                OnPropertyChanged(nameof(HasBookAuthors));
            }
        }
    }

    public string BookSourceSummary
    {
        get => _bookSourceSummary;
        private set => SetProperty(ref _bookSourceSummary, value);
    }

    public BookBlockItemViewModel? SelectedBlock
    {
        get => _selectedBlock;
        set
        {
            if (SetProperty(ref _selectedBlock, value))
            {
                PlayFromSelectedCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public BookChapter? SelectedChapter
    {
        get => _selectedChapter;
        set
        {
            if (SetProperty(ref _selectedChapter, value) && !_isUpdatingSelectionInternally && value is not null)
            {
                JumpToChapter(value);
            }
        }
    }

    public int ActiveBlockIndex
    {
        get => _activeBlockIndex;
        private set
        {
            if (_activeBlockIndex == value)
            {
                return;
            }

            if (_activeBlockIndex >= 0 && _activeBlockIndex < Blocks.Count)
            {
                Blocks[_activeBlockIndex].IsActive = false;
            }

            _activeBlockIndex = value;

            if (_activeBlockIndex >= 0 && _activeBlockIndex < Blocks.Count)
            {
                Blocks[_activeBlockIndex].IsActive = true;
                ScrollToBlockRequested?.Invoke(this, _activeBlockIndex);
            }

            OnPropertyChanged();
            UpdateProgressDisplay();
            SyncSelectedChapterWithActiveBlock();
        }
    }

    public VoiceDescriptor? SelectedVoice
    {
        get => _selectedVoice;
        set
        {
            if (!SetProperty(ref _selectedVoice, value))
            {
                return;
            }

            OnPropertyChanged(nameof(CanUseSpeech));
            RefreshCommandStates();

            if (_isInitializing || value is null)
            {
                return;
            }

            try
            {
                _playbackController.SetVoice(value.Name);
                _settings.SelectedVoiceName = value.Name;
                SaveSettingsInBackground();
                StatusText = $"Выбран голос: {value.DisplayName}";
            }
            catch (Exception ex)
            {
                _logger.Error($"Не удалось выбрать голос «{value.Name}».", ex);
                StatusText = $"Ошибка выбора голоса: {ex.Message}";
            }
        }
    }

    public int SpeechRate
    {
        get => _speechRate;
        set
        {
            var clamped = Math.Clamp(value, -10, 10);
            if (!SetProperty(ref _speechRate, clamped))
            {
                return;
            }

            OnPropertyChanged(nameof(SpeechRateLabel));

            if (_isInitializing)
            {
                return;
            }

            _playbackController.SetRate(clamped);
            _settings.SpeechRate = clamped;
            SaveSettingsInBackground();
        }
    }

    public string SpeechRateLabel => SpeechRate > 0 ? $"+{SpeechRate}" : SpeechRate.ToString();

    public int Volume
    {
        get => _volume;
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            if (!SetProperty(ref _volume, clamped))
            {
                return;
            }

            OnPropertyChanged(nameof(VolumeLabel));

            if (_isInitializing)
            {
                return;
            }

            _playbackController.SetVolume(clamped);
            _settings.Volume = clamped;
            SaveSettingsInBackground();
        }
    }

    public string VolumeLabel => $"{Volume}%";

    public double ReadingFontSize
    {
        get => _readingFontSize;
        set
        {
            var clamped = Math.Clamp(Math.Round(value, 1), 11.0, 36.0);
            if (!SetProperty(ref _readingFontSize, clamped))
            {
                return;
            }

            OnPropertyChanged(nameof(ReadingFontSizeLabel));
            UpdateAllBlockStyles();

            if (_isInitializing)
            {
                return;
            }

            _settings.ReadingFontSize = clamped;
            SaveSettingsInBackground();
        }
    }

    public string ReadingFontSizeLabel => $"{ReadingFontSize:0} пт";

    public bool IsDarkTheme
    {
        get => _isDarkTheme;
        private set
        {
            if (SetProperty(ref _isDarkTheme, value))
            {
                OnPropertyChanged(nameof(ThemeButtonText));
                UpdateAllBlockStyles();
            }
        }
    }

    public string ThemeButtonText => IsDarkTheme ? "☀ Светлая" : "🌙 Тёмная";

    public PlaybackState PlaybackState
    {
        get => _playbackState;
        private set
        {
            if (SetProperty(ref _playbackState, value))
            {
                OnPropertyChanged(nameof(PauseResumeButtonText));
                OnPropertyChanged(nameof(PlaybackStateLabel));
                RefreshCommandStates();
            }
        }
    }

    public string PauseResumeButtonText => PlaybackState == PlaybackState.Paused ? "Продолжить" : "Пауза";

    public string PlaybackStateLabel => PlaybackState switch
    {
        PlaybackState.Idle => "Ожидание",
        PlaybackState.Playing => "Озвучивание",
        PlaybackState.Paused => "Пауза",
        PlaybackState.Stopping => "Остановка...",
        PlaybackState.Error => "Ошибка речи",
        _ => "Ожидание"
    };

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public double ProgressPercent
    {
        get => _progressPercent;
        private set => SetProperty(ref _progressPercent, value);
    }

    public string ProgressText
    {
        get => _progressText;
        private set => SetProperty(ref _progressText, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                CancelLoadingCommand.NotifyCanExecuteChanged();
                RefreshCommandStates();
            }
        }
    }

    public string? BannerMessage
    {
        get => _bannerMessage;
        private set
        {
            if (SetProperty(ref _bannerMessage, value))
            {
                OnPropertyChanged(nameof(HasBanner));
            }
        }
    }

    public void AttachDialogHost(ILinuxDialogHost dialogHost)
    {
        _dialogHost = dialogHost;
    }

    public async Task InitializeAsync()
    {
        _isInitializing = true;
        try
        {
            var loadResult = await _settingsStore.LoadAsync();
            _settings = loadResult.Settings;

            if (loadResult.WasCorrupted && !string.IsNullOrWhiteSpace(loadResult.WarningMessage))
            {
                BannerMessage = loadResult.WarningMessage;
            }

            SpeechRate = _settings.SpeechRate;
            Volume = _settings.Volume;
            ReadingFontSize = _settings.ReadingFontSize;
            ApplyThemeInternal(string.Equals(_settings.Theme, "Dark", StringComparison.OrdinalIgnoreCase), saveSettings: false);

            LoadVoicesInternal(_settings.SelectedVoiceName);

            _playbackController.SetRate(SpeechRate);
            _playbackController.SetVolume(Volume);
            if (SelectedVoice is not null)
            {
                _playbackController.SetVoice(SelectedVoice.Name);
            }
        }
        finally
        {
            _isInitializing = false;
            RefreshCommandStates();
        }

        if (!string.IsNullOrWhiteSpace(_startupFilePath) && File.Exists(_startupFilePath))
        {
            await LoadBookFileAsync(_startupFilePath, new BookLoadOptions(), isRestoreOnStartup: false);
            return;
        }

        if (!string.IsNullOrWhiteSpace(_settings.LastBookPath))
        {
            if (File.Exists(_settings.LastBookPath))
            {
                var options = new BookLoadOptions(
                    ArchiveEntryName: _settings.LastArchiveEntryName,
                    EncodingName: _settings.LastEncodingName);

                await LoadBookFileAsync(_settings.LastBookPath, options, isRestoreOnStartup: true);
            }
            else
            {
                BannerMessage = $"Последняя открытая книга не найдена: {Path.GetFileName(_settings.LastBookPath)}. Откройте файл заново.";
                StatusText = "Последний файл книги недоступен.";
            }
        }
    }

    public void AdjustFontSize(double delta)
    {
        ReadingFontSize = Math.Clamp(ReadingFontSize + delta, 11.0, 36.0);
    }

    public async Task OpenFilePathAsync(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        if (!_bookLoader.IsSupported(filePath))
        {
            if (_dialogHost is not null)
            {
                await _dialogHost.ShowMessageAsync(
                    "Неподдерживаемый формат",
                    "BookSpeaker поддерживает форматы .fb2, .fb2.zip и .txt.");
            }

            return;
        }

        await LoadBookFileAsync(filePath, options: null, isRestoreOnStartup: false);
    }

    public void PlayFromBlock(BookBlockItemViewModel? block)
    {
        if (block is null || !CanUseSpeech || IsLoading)
        {
            return;
        }

        SelectedBlock = block;
        _playbackController.PlayFrom(block.Index);
    }

    private async Task OpenFileAsync()
    {
        if (_dialogHost is null)
        {
            return;
        }

        var path = await _dialogHost.ShowOpenBookDialogAsync();
        if (!string.IsNullOrWhiteSpace(path))
        {
            await OpenFilePathAsync(path);
        }
    }

    private void CancelLoading()
    {
        _loadCts?.Cancel();
        StatusText = "Отмена загрузки книги...";
    }

    private async Task LoadBookFileAsync(string filePath, BookLoadOptions? options, bool isRestoreOnStartup)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        _playbackController.Stop();

        IsLoading = true;
        StatusText = $"Загрузка книги «{Path.GetFileName(filePath)}»...";

        try
        {
            var currentOptions = options;

            while (true)
            {
                var result = await _bookLoader.LoadAsync(filePath, currentOptions, ct);

                if (result.Status == BookLoadStatus.RequiresArchiveEntrySelection)
                {
                    IsLoading = false;
                    if (_dialogHost is null)
                    {
                        return;
                    }

                    var chosen = await _dialogHost.ShowArchiveEntryPickerAsync(filePath, result.AvailableArchiveEntries);
                    if (chosen is null)
                    {
                        StatusText = "Открытие архива отменено.";
                        return;
                    }

                    IsLoading = true;
                    StatusText = $"Чтение «{chosen.DisplayName}» из архива...";
                    currentOptions = (currentOptions ?? new BookLoadOptions()) with { ArchiveEntryName = chosen.EntryFullName };
                    continue;
                }

                if (result.Status == BookLoadStatus.RequiresEncodingSelection)
                {
                    IsLoading = false;
                    if (_dialogHost is null)
                    {
                        return;
                    }

                    var chosen = await _dialogHost.ShowEncodingPickerAsync(filePath, result.SuggestedEncodings);
                    if (chosen is null)
                    {
                        StatusText = "Открытие текстового файла отменено.";
                        return;
                    }

                    IsLoading = true;
                    StatusText = $"Чтение файла в кодировке {chosen.DisplayName}...";
                    currentOptions = (currentOptions ?? new BookLoadOptions()) with { EncodingName = chosen.WebName };
                    continue;
                }

                if (result.Document is null)
                {
                    throw new BookFormatException("Загрузчик не вернул содержимое книги.");
                }

                ApplyLoadedDocument(result.Document, isRestoreOnStartup);
                return;
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = "Загрузка книги отменена.";
        }
        catch (Exception ex) when (ex is BookFormatException or FileNotFoundException or IOException or UnauthorizedAccessException)
        {
            _logger.Error($"Ошибка открытия книги: {ex.Message}", ex);
            StatusText = $"Не удалось открыть книгу: {ex.Message}";
            BannerMessage = ex.Message;

            if (!isRestoreOnStartup && _dialogHost is not null)
            {
                await _dialogHost.ShowMessageAsync("Не удалось открыть книгу", ex.Message);
            }
        }
        catch (Exception ex)
        {
            _logger.Error("Непредвиденная ошибка при открытии книги.", ex);
            StatusText = "Произошла ошибка при открытии файла.";
            if (!isRestoreOnStartup && _dialogHost is not null)
            {
                await _dialogHost.ShowMessageAsync("Ошибка", $"Произошла непредвиденная ошибка:\n{ex.Message}");
            }
        }
        finally
        {
            IsLoading = false;
            RefreshCommandStates();
        }
    }

    private void ApplyLoadedDocument(BookDocument document, bool isRestoreOnStartup)
    {
        _currentDocument = document;

        var storageKey = document.GetStorageKey();
        _settings.BookPositions.TryGetValue(storageKey, out var savedPosition);

        var validation = ReadingPositionValidator.Validate(document, savedPosition);
        var restoredBlockIndex = validation.ResolvedBlockIndex;

        BookTitle = document.Title;
        BookAuthors = document.Authors.Count > 0 ? string.Join(", ", document.Authors) : string.Empty;

        var sourceSummary = string.IsNullOrWhiteSpace(document.ArchiveEntryName)
            ? $"{Path.GetFileName(document.SourcePath)} • Кодировка: {document.SourceEncodingName} • Абзацев: {document.Blocks.Count}"
            : $"{Path.GetFileName(document.SourcePath)} → {document.ArchiveEntryName} • Абзацев: {document.Blocks.Count}";
        BookSourceSummary = sourceSummary;

        Blocks.Clear();
        foreach (var block in document.Blocks)
        {
            Blocks.Add(new BookBlockItemViewModel(block, ReadingFontSize, IsDarkTheme));
        }

        Chapters.Clear();
        foreach (var chapter in document.Chapters)
        {
            Chapters.Add(chapter);
        }

        OnPropertyChanged(nameof(HasBook));
        OnPropertyChanged(nameof(HasChapters));

        // Позиция восстанавливается БЕЗ автоматического старта озвучивания.
        _playbackController.LoadDocument(document, restoredBlockIndex);

        _activeBlockIndex = -1;
        ActiveBlockIndex = restoredBlockIndex;

        if (restoredBlockIndex >= 0 && restoredBlockIndex < Blocks.Count)
        {
            SelectedBlock = Blocks[restoredBlockIndex];
        }

        if (!string.IsNullOrWhiteSpace(validation.WarningMessage))
        {
            BannerMessage = validation.WarningMessage;
            StatusText = validation.WarningMessage;
        }
        else
        {
            UpdateVoiceBannerState();
            StatusText = restoredBlockIndex > 0
                ? $"Позиция восстановлена: абзац {restoredBlockIndex + 1} из {Blocks.Count}. Нажмите «Читать» для продолжения."
                : $"Книга открыта: {Blocks.Count} абзацев. Готово к чтению.";
        }

        RecordBookPositionInSettings(document, restoredBlockIndex);
        SaveSettingsInBackground();
        RefreshCommandStates();
    }

    private void LoadVoicesInternal(string? preferredVoiceName)
    {
        Voices.Clear();
        var installed = _speechEngine.GetInstalledVoices();
        foreach (var voice in installed)
        {
            Voices.Add(voice);
        }

        OnPropertyChanged(nameof(HasVoices));

        if (Voices.Count > 0)
        {
            VoiceDescriptor? match = null;
            if (!string.IsNullOrWhiteSpace(preferredVoiceName))
            {
                match = Voices.FirstOrDefault(v =>
                    string.Equals(v.Name, preferredVoiceName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(v.Id, preferredVoiceName, StringComparison.OrdinalIgnoreCase));
            }

            match ??= Voices.FirstOrDefault(v =>
                v.CultureName.StartsWith("ru", StringComparison.OrdinalIgnoreCase));

            match ??= Voices[0];
            SelectedVoice = match;
        }
        else
        {
            SelectedVoice = null;
        }

        OnPropertyChanged(nameof(CanUseSpeech));
        UpdateVoiceBannerState();
    }

    private void UpdateVoiceBannerState()
    {
        if (Voices.Count == 0)
        {
            BannerMessage =
                "Локальные голоса Linux TTS не найдены. Установите RHVoice: sudo apt install rhvoice rhvoice-russian — и нажмите «Обновить».";
            return;
        }

        if (_speechEngine.AudioPlayer is null)
        {
            BannerMessage =
                "Не найдена утилита вывода звука (paplay / pw-play / aplay). Установите pulseaudio-utils или alsa-utils.";
            return;
        }

        if (BannerMessage is not null && (BannerMessage.Contains("TTS") || BannerMessage.Contains("звука")))
        {
            BannerMessage = null;
        }
    }

    private bool CanPlay() => HasBook && CanUseSpeech && !IsLoading;

    private void ExecutePlay()
    {
        if (!HasBook)
        {
            return;
        }

        if (PlaybackState == PlaybackState.Paused)
        {
            _playbackController.Resume();
            return;
        }

        var startIndex = ActiveBlockIndex >= 0 ? ActiveBlockIndex : 0;
        _playbackController.PlayFrom(startIndex);
    }

    private bool CanPlayFromSelected() => HasBook && SelectedBlock is not null && CanUseSpeech && !IsLoading;

    private void ExecutePlayFromSelected()
    {
        if (SelectedBlock is null)
        {
            return;
        }

        _playbackController.PlayFrom(SelectedBlock.Index);
    }

    private bool CanPauseOrResume() =>
        PlaybackState is PlaybackState.Playing or PlaybackState.Paused;

    private void ExecutePauseOrResume()
    {
        if (PlaybackState == PlaybackState.Playing)
        {
            _playbackController.Pause();
        }
        else if (PlaybackState == PlaybackState.Paused)
        {
            _playbackController.Resume();
        }
    }

    private void ExecuteTogglePlayPauseShortcut()
    {
        if (!HasBook || !CanUseSpeech)
        {
            return;
        }

        if (PlaybackState == PlaybackState.Playing)
        {
            _playbackController.Pause();
        }
        else if (PlaybackState == PlaybackState.Paused)
        {
            _playbackController.Resume();
        }
        else
        {
            ExecutePlay();
        }
    }

    private bool CanStop() =>
        PlaybackState is PlaybackState.Playing or PlaybackState.Paused or PlaybackState.Stopping or PlaybackState.Error;

    private void ExecuteStop() => _playbackController.Stop();

    private bool CanNavigateBlocks() => HasBook && !IsLoading;

    private void ExecutePreviousBlock() => _playbackController.PreviousBlock();

    private void ExecuteNextBlock() => _playbackController.NextBlock();

    private void JumpToChapter(BookChapter chapter)
    {
        if (!HasBook)
        {
            return;
        }

        var target = Math.Clamp(chapter.StartBlockIndex, 0, Blocks.Count - 1);
        if (PlaybackState is PlaybackState.Playing or PlaybackState.Paused)
        {
            _playbackController.PlayFrom(target);
        }
        else
        {
            _playbackController.LoadDocument(_currentDocument, target);
            ActiveBlockIndex = target;
            SelectedBlock = Blocks[target];
            PersistCurrentPosition();
        }
    }

    private async Task ExecuteSpeakTestPhraseAsync()
    {
        if (!CanUseSpeech)
        {
            if (_dialogHost is not null)
            {
                await _dialogHost.ShowMessageAsync("Нет доступных голосов", LinuxSpeechDiagnostics.NoVoicesInstruction);
            }

            return;
        }

        StatusText = "Воспроизведение тестовой фразы...";
        _playbackController.SpeakTestPhrase(LinuxSpeechDiagnostics.DefaultTestPhrase);
    }

    private void ExecuteRefreshVoices()
    {
        var previousName = SelectedVoice?.Name ?? _settings.SelectedVoiceName;
        _isInitializing = true;
        try
        {
            LoadVoicesInternal(previousName);
            if (SelectedVoice is not null)
            {
                _playbackController.SetVoice(SelectedVoice.Name);
            }
        }
        finally
        {
            _isInitializing = false;
            RefreshCommandStates();
        }

        StatusText = Voices.Count > 0
            ? $"Список голосов обновлён: найдено {Voices.Count}."
            : "Локальные голоса Linux TTS не обнаружены.";
    }

    private void ExecuteToggleTheme()
    {
        ApplyThemeInternal(!IsDarkTheme, saveSettings: true);
    }

    private void ApplyThemeInternal(bool isDark, bool saveSettings)
    {
        _applyTheme(isDark);
        IsDarkTheme = isDark;
        if (saveSettings)
        {
            _settings.Theme = isDark ? "Dark" : "Light";
            SaveSettingsInBackground();
            StatusText = isDark ? "Включена тёмная тема оформления." : "Включена светлая тема оформления.";
        }
    }

    private async Task ExecuteShowDiagnosticsAsync()
    {
        if (_dialogHost is null)
        {
            return;
        }

        var report = LinuxSpeechDiagnostics.BuildReport(
            Assembly.GetEntryAssembly() ?? typeof(LinuxMainViewModel).Assembly,
            _paths.SettingsFilePath,
            _paths.LogsDirectory,
            Voices.ToList(),
            _speechEngine.AudioPlayer);

        await _dialogHost.ShowDiagnosticsAsync(report);
    }

    private void OnPlaybackStateChanged(object? sender, PlaybackStateChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed)
            {
                return;
            }

            var snapshot = e.Snapshot;
            PlaybackState = snapshot.State;

            if (snapshot.State == PlaybackState.Error && !string.IsNullOrWhiteSpace(snapshot.ErrorMessage))
            {
                StatusText = snapshot.ErrorMessage;
                BannerMessage = snapshot.ErrorMessage;
            }
            else if (HasBook)
            {
                var blockNum = Math.Clamp(snapshot.CurrentBlockIndex + 1, 1, Blocks.Count);
                StatusText = snapshot.State switch
                {
                    PlaybackState.Playing => $"Озвучивание: абзац {blockNum} из {Blocks.Count}",
                    PlaybackState.Paused => $"Пауза на абзаце {blockNum} из {Blocks.Count}",
                    PlaybackState.Stopping => "Остановка озвучивания...",
                    PlaybackState.Idle => $"Остановлено на абзаце {blockNum} из {Blocks.Count}",
                    _ => StatusText
                };
            }
            else
            {
                StatusText = snapshot.State switch
                {
                    PlaybackState.Playing => "Воспроизведение тестовой фразы...",
                    PlaybackState.Idle => "Готово к работе.",
                    _ => StatusText
                };
            }
        });
    }

    private void OnControllerBlockChanged(object? sender, CurrentBlockChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !HasBook)
            {
                return;
            }

            var clamped = Math.Clamp(e.BlockIndex, 0, Blocks.Count - 1);
            ActiveBlockIndex = clamped;
            SelectedBlock = Blocks[clamped];
            PersistCurrentPosition();
        });
    }

    private void UpdateAllBlockStyles()
    {
        foreach (var block in Blocks)
        {
            block.UpdateVisualStyle(ReadingFontSize, IsDarkTheme);
        }
    }

    private void UpdateProgressDisplay()
    {
        if (!HasBook || ActiveBlockIndex < 0)
        {
            ProgressPercent = 0;
            ProgressText = "Позиция в тексте: 0%";
            return;
        }

        var percent = Blocks.Count <= 1
            ? 100.0
            : Math.Round((ActiveBlockIndex + 1) * 100.0 / Blocks.Count, 1);
        ProgressPercent = percent;
        ProgressText = $"Позиция в тексте: {percent:0.#}% (абзац {ActiveBlockIndex + 1} из {Blocks.Count})";
    }

    private void SyncSelectedChapterWithActiveBlock()
    {
        if (Chapters.Count == 0 || ActiveBlockIndex < 0)
        {
            return;
        }

        BookChapter? current = null;
        foreach (var chapter in Chapters)
        {
            if (chapter.StartBlockIndex <= ActiveBlockIndex)
            {
                current = chapter;
            }
            else
            {
                break;
            }
        }

        if (current is not null && !ReferenceEquals(_selectedChapter, current))
        {
            _isUpdatingSelectionInternally = true;
            try
            {
                SelectedChapter = current;
            }
            finally
            {
                _isUpdatingSelectionInternally = false;
            }
        }
    }

    private void PersistCurrentPosition()
    {
        if (_currentDocument is null || ActiveBlockIndex < 0)
        {
            return;
        }

        RecordBookPositionInSettings(_currentDocument, ActiveBlockIndex);
        SaveSettingsInBackground();
    }

    private void RecordBookPositionInSettings(BookDocument document, int blockIndex)
    {
        _settings.LastBookPath = document.SourcePath;
        _settings.LastArchiveEntryName = document.ArchiveEntryName;
        _settings.LastEncodingName = document.SourceEncodingName;
        _settings.LastBlockIndex = blockIndex;
        _settings.BookPositions[document.GetStorageKey()] = ReadingPositionValidator.CreatePosition(document, blockIndex);
    }

    private void SaveSettingsInBackground()
    {
        var snapshot = CloneSettings(_settings);
        var nextCts = new CancellationTokenSource();
        var previousCts = Interlocked.Exchange(ref _saveSettingsCts, nextCts);
        if (previousCts is not null)
        {
            try { previousCts.Cancel(); } catch { /* игнорируем */ }
            previousCts.Dispose();
        }

        var token = nextCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(250, token).ConfigureAwait(false);
                if (token.IsCancellationRequested || _disposed)
                {
                    return;
                }

                await _settingsStore.SaveAsync(snapshot, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Заменено более новым изменением.
            }
            catch (Exception ex)
            {
                _logger.Warning($"Не удалось сохранить настройки в фоне: {ex.Message}");
            }
        });
    }

    public void SaveOnWindowClosing(double width, double height, bool isMaximized)
    {
        try
        {
            _loadCts?.Cancel();
            _playbackController.Stop();

            _settings.WindowWidth = width;
            _settings.WindowHeight = height;
            _settings.IsWindowMaximized = isMaximized;
            _settings.SpeechRate = SpeechRate;
            _settings.Volume = Volume;
            _settings.ReadingFontSize = ReadingFontSize;
            _settings.Theme = IsDarkTheme ? "Dark" : "Light";
            _settings.SelectedVoiceName = SelectedVoice?.Name ?? _settings.SelectedVoiceName;

            if (_currentDocument is not null && ActiveBlockIndex >= 0)
            {
                RecordBookPositionInSettings(_currentDocument, ActiveBlockIndex);
            }

            _settingsStore.SaveSync(_settings);
        }
        catch (Exception ex)
        {
            _logger.Error($"Ошибка сохранения настроек при закрытии: {ex.Message}", ex);
        }
    }

    private static AppSettings CloneSettings(AppSettings source) =>
        new()
        {
            SelectedVoiceName = source.SelectedVoiceName,
            SpeechRate = source.SpeechRate,
            Volume = source.Volume,
            LastBookPath = source.LastBookPath,
            LastArchiveEntryName = source.LastArchiveEntryName,
            LastEncodingName = source.LastEncodingName,
            LastBlockIndex = source.LastBlockIndex,
            WindowWidth = source.WindowWidth,
            WindowHeight = source.WindowHeight,
            WindowLeft = source.WindowLeft,
            WindowTop = source.WindowTop,
            IsWindowMaximized = source.IsWindowMaximized,
            ReadingFontSize = source.ReadingFontSize,
            Theme = source.Theme,
            BookPositions = new Dictionary<string, ReadingPosition>(source.BookPositions, StringComparer.OrdinalIgnoreCase)
        };

    private void RefreshCommandStates()
    {
        PlayCommand.NotifyCanExecuteChanged();
        PlayFromSelectedCommand.NotifyCanExecuteChanged();
        PauseOrResumeCommand.NotifyCanExecuteChanged();
        TogglePlayPauseShortcutCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        PreviousBlockCommand.NotifyCanExecuteChanged();
        NextBlockCommand.NotifyCanExecuteChanged();
        SpeakTestPhraseCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        var pending = Interlocked.Exchange(ref _saveSettingsCts, null);
        if (pending is not null)
        {
            try { pending.Cancel(); } catch { /* игнорируем */ }
            pending.Dispose();
        }

        _playbackController.StateChanged -= OnPlaybackStateChanged;
        _playbackController.CurrentBlockChanged -= OnControllerBlockChanged;
        _playbackController.Dispose();
        _speechEngine.Dispose();
    }
}
