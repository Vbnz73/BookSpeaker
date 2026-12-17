using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using BookSpeaker.App.Services;
using BookSpeaker.Core.Formats;
using BookSpeaker.Core.Models;
using BookSpeaker.Core.Services;
using BookSpeaker.Core.Speech;
using BookSpeaker.Core.Storage;
using BookSpeaker.Core.Text;
using BookSpeaker.Formats;
using BookSpeaker.Speech;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BookSpeaker.App.ViewModels;

/// <summary>
/// Главная ViewModel приложения BookSpeaker.
/// </summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly IBookLoader _bookLoader;
    private readonly ISpeechEngine? _speechEngine;
    private readonly ISpeechPlaybackController? _playbackController;
    private readonly ISettingsStore _settingsStore;
    private readonly AppPaths _paths;
    private readonly IDiagnosticLogger _logger;
    private readonly IDispatcherService _dispatcher;
    private readonly IDialogService _dialogService;
    private readonly IThemeService _themeService;

    private AppSettings _settings = new();
    private BookDocument? _currentDocument;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _saveSettingsCts;
    private bool _isInitializing;
    private bool _isUpdatingSelectionInternally;
    private bool _disposed;

    private string _bookTitle = "Книга не открыта";
    private string _bookAuthors = string.Empty;
    private string _bookSourceSummary = "Откройте файл .fb2, .fb2.zip, .txt или .md либо перетащите его в окно";
    private BookBlockViewModel? _selectedBlock;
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
    private bool _isBannerError;
    private string? _speechInitError;
    private string _searchQuery = string.Empty;
    private IReadOnlyList<BookTextSearchMatch> _searchMatches = Array.Empty<BookTextSearchMatch>();
    private int _currentSearchMatchIndex = -1;
    private BookmarkViewModel? _selectedBookmark;
    private readonly IBookmarkStore _bookmarkStore;
    // Снимки закладок записываются строго по порядку, а закрытие ждёт последнюю запись.
    private readonly object _bookmarkSaveSync = new();
    private Task _bookmarkSaveTask = Task.CompletedTask;

    public MainViewModel(
        IBookLoader bookLoader,
        ISpeechEngine? speechEngine,
        ISpeechPlaybackController? playbackController,
        ISettingsStore settingsStore,
        AppPaths paths,
        IDiagnosticLogger logger,
        IDispatcherService dispatcher,
        IDialogService dialogService,
        IThemeService themeService,
        string? speechInitError = null)
    {
        _bookLoader = bookLoader ?? throw new ArgumentNullException(nameof(bookLoader));
        _speechEngine = speechEngine;
        _playbackController = playbackController;
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _bookmarkStore = new JsonBookmarkStore(paths);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _themeService = themeService ?? throw new ArgumentNullException(nameof(themeService));
        _speechInitError = speechInitError;

        Blocks = new ObservableCollection<BookBlockViewModel>();
        Bookmarks = new ObservableCollection<BookmarkViewModel>();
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
        SpeakTestPhraseCommand = new RelayCommand(ExecuteSpeakTestPhrase, () => CanUseSpeech);
        ShowDiagnosticsCommand = new RelayCommand(ExecuteShowDiagnostics);
        RefreshVoicesCommand = new RelayCommand(ExecuteRefreshVoices);
        ToggleThemeCommand = new RelayCommand(ExecuteToggleTheme);
        IncreaseFontSizeCommand = new RelayCommand(() => AdjustFontSize(1));
        DecreaseFontSizeCommand = new RelayCommand(() => AdjustFontSize(-1));
        ResetFontSizeCommand = new RelayCommand(() => ReadingFontSize = 16.0);
        FindNextCommand = new RelayCommand(ExecuteFindNext, () => _searchMatches.Count > 0);
        FindPreviousCommand = new RelayCommand(ExecuteFindPrevious, () => _searchMatches.Count > 0);

        if (_playbackController is not null)
        {
            _playbackController.StateChanged += OnPlaybackStateChanged;
            _playbackController.CurrentBlockChanged += OnControllerBlockChanged;
        }
    }

    public event EventHandler<int>? ScrollToBlockRequested;
    public event EventHandler? SettingsLoaded;
    public event EventHandler<BookTextSearchMatch>? SearchMatchSelected;

    public ObservableCollection<BookBlockViewModel> Blocks { get; }
    public ObservableCollection<BookmarkViewModel> Bookmarks { get; }

    public BookmarkViewModel? SelectedBookmark
    {
        get => _selectedBookmark;
        set => SetProperty(ref _selectedBookmark, value);
    }

    public bool HasBookmarks => Bookmarks.Count > 0;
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
    public IRelayCommand SpeakTestPhraseCommand { get; }
    public IRelayCommand ShowDiagnosticsCommand { get; }
    public IRelayCommand RefreshVoicesCommand { get; }
    public IRelayCommand ToggleThemeCommand { get; }
    public IRelayCommand IncreaseFontSizeCommand { get; }
    public IRelayCommand DecreaseFontSizeCommand { get; }
    public IRelayCommand ResetFontSizeCommand { get; }
    public IRelayCommand FindNextCommand { get; }
    public IRelayCommand FindPreviousCommand { get; }

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value ?? string.Empty))
                RebuildSearchMatches();
        }
    }

    public string SearchResultText
    {
        get
        {
            if (string.IsNullOrWhiteSpace(SearchQuery))
                return string.Empty;
            if (_searchMatches.Count == 0)
                return "\u0421\u043e\u0432\u043f\u0430\u0434\u0435\u043d\u0438\u0439 \u043d\u0435\u0442";
            return _currentSearchMatchIndex < 0
                ? $"\u041d\u0430\u0439\u0434\u0435\u043d\u043e: {_searchMatches.Count}"
                : $"{_currentSearchMatchIndex + 1} \u0438\u0437 {_searchMatches.Count}";
        }
    }

    public AppSettings CurrentSettings => _settings;

    /// <summary>
    /// Озвучивает произвольный вставленный текст выбранным движком и голосом,
    /// не заменяя открытую книгу и не меняя её текущую позицию.
    /// </summary>
    public void SpeakQuickText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        if (!CanUseSpeech || _playbackController is null)
        {
            StatusText = "Сначала выберите доступный голос.";
            return;
        }

        _playbackController.SpeakTestPhrase(text);
        StatusText = "Озвучивается вставленный текст.";
    }

    public void ToggleQuickReadPause()
    {
        if (PauseOrResumeCommand.CanExecute(null))
            PauseOrResumeCommand.Execute(null);
    }

    public void StopQuickRead()
    {
        _playbackController?.Stop();
        StatusText = "Озвучивание остановлено.";
    }

    public void MarkFirstRunCompleted()
    {
        if (_settings.HasCompletedFirstRun)
            return;

        _settings.HasCompletedFirstRun = true;
        SaveSettingsInBackground();
    }

    public string ProcessBitnessBadge => "x64";

    public bool HasBook => _currentDocument is not null && Blocks.Count > 0;

    public bool HasChapters => Chapters.Count > 0;

    public bool HasVoices => Voices.Count > 0;

    public bool CanUseSpeech => _playbackController is not null && _speechEngine is not null && SelectedVoice is not null;

    public string BookTitle
    {
        get => _bookTitle;
        private set => SetProperty(ref _bookTitle, value);
    }

    public string BookAuthors
    {
        get => _bookAuthors;
        private set => SetProperty(ref _bookAuthors, value);
    }

    public string BookSourceSummary
    {
        get => _bookSourceSummary;
        private set => SetProperty(ref _bookSourceSummary, value);
    }

    public BookBlockViewModel? SelectedBlock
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
            if (SetProperty(ref _selectedChapter, value) && value is not null && !_isUpdatingSelectionInternally)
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
            OnPropertyChanged();

            if (_activeBlockIndex >= 0 && _activeBlockIndex < Blocks.Count)
            {
                Blocks[_activeBlockIndex].IsActive = true;
                UpdateSelectedChapterFromBlock(_activeBlockIndex);
                UpdateProgressDisplay(_activeBlockIndex);
                ScrollToBlockRequested?.Invoke(this, _activeBlockIndex);
            }
            else
            {
                UpdateProgressDisplay(0);
            }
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

            if (_isInitializing || value is null || _playbackController is null)
            {
                return;
            }

            _playbackController.SetVoice(value.Id);
            _settings.SelectedVoiceId = value.Id;
            _settings.SelectedVoiceName = value.Name;
            _logger.Info($"Выбран голос {value.Engine}: {value.Name} ({value.CultureName}).");
            SaveSettingsInBackground();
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

            _playbackController?.SetRate(clamped);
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

            _playbackController?.SetVolume(clamped);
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
                OnPropertyChanged(nameof(ThemeToggleButtonText));
            }
        }
    }

    public string ThemeToggleButtonText => IsDarkTheme ? "Светлая тема" : "Тёмная тема";

    public void AdjustFontSize(int deltaSteps)
    {
        if (deltaSteps == 0)
        {
            return;
        }

        ReadingFontSize = Math.Clamp(ReadingFontSize + deltaSteps, 11.0, 36.0);
    }

    private void ExecuteToggleTheme()
    {
        ApplyTheme(!IsDarkTheme, saveSettings: true);
    }

    private void ApplyTheme(bool dark, bool saveSettings)
    {
        var themeName = dark ? "Dark" : "Light";
        _themeService.ApplyTheme(themeName);
        IsDarkTheme = dark;
        _settings.Theme = themeName;

        if (saveSettings && !_isInitializing)
        {
            SaveSettingsInBackground();
        }
    }

    public PlaybackState PlaybackState
    {
        get => _playbackState;
        private set
        {
            if (SetProperty(ref _playbackState, value))
            {
                OnPropertyChanged(nameof(PauseResumeButtonText));
                RefreshCommandStates();
            }
        }
    }

    public string PauseResumeButtonText => PlaybackState == PlaybackState.Paused ? "Продолжить" : "Пауза";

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
        private set => SetProperty(ref _bannerMessage, value);
    }

    public bool IsBannerError
    {
        get => _isBannerError;
        private set => SetProperty(ref _isBannerError, value);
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
                IsBannerError = false;
            }

            SpeechRate = _settings.SpeechRate;
            Volume = _settings.Volume;
            ReadingFontSize = _settings.ReadingFontSize;
            ApplyTheme(string.Equals(_settings.Theme, "Dark", StringComparison.OrdinalIgnoreCase), saveSettings: false);

            LoadVoicesInternal(_settings.SelectedVoiceId ?? _settings.SelectedVoiceName);

            if (_playbackController is not null)
            {
                _playbackController.SetRate(SpeechRate);
                _playbackController.SetVolume(Volume);
                if (SelectedVoice is not null)
                {
                    _playbackController.SetVoice(SelectedVoice.Id);
                }
            }
        }
        finally
        {
            _isInitializing = false;
            RefreshCommandStates();
        }

        SettingsLoaded?.Invoke(this, EventArgs.Empty);

        // Восстановление последней открытой книги без автоматического запуска озвучивания.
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
                StatusText = "Последний открытый файл книги не найден на диске.";
                _logger.Warning("Последний открытый файл книги отсутствует на диске при запуске.");
            }
        }
    }

    public bool CanAcceptDroppedFile(string filePath) => _bookLoader.IsSupported(filePath);

    public Task OpenDroppedFileAsync(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return Task.CompletedTask;
        }

        return LoadBookFileAsync(filePath, options: null, isRestoreOnStartup: false);
    }

    private async Task OpenFileAsync()
    {
        var path = _dialogService.PickBookFile();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        await LoadBookFileAsync(path, options: null, isRestoreOnStartup: false);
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
                    var pickedEntry = _dialogService.PickArchiveEntry(filePath, result.AvailableArchiveEntries);
                    if (pickedEntry is null)
                    {
                        StatusText = "Открытие архива отменено пользователем.";
                        return;
                    }

                    IsLoading = true;
                    StatusText = $"Чтение «{pickedEntry.DisplayName}» из архива...";
                    currentOptions = (currentOptions ?? new BookLoadOptions()) with { ArchiveEntryName = pickedEntry.EntryFullName };
                    continue;
                }

                if (result.Status == BookLoadStatus.RequiresEncodingSelection)
                {
                    IsLoading = false;
                    var pickedEncoding = _dialogService.PickEncoding(filePath, result.SuggestedEncodings);
                    if (pickedEncoding is null)
                    {
                        StatusText = "Открытие текстового файла отменено пользователем.";
                        return;
                    }

                    IsLoading = true;
                    StatusText = $"Чтение файла в кодировке {pickedEncoding.DisplayName}...";
                    currentOptions = (currentOptions ?? new BookLoadOptions()) with { EncodingName = pickedEncoding.WebName };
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
            _logger.Error($"Не удалось открыть книгу ({Path.GetExtension(filePath)}): {ex.Message}", ex);
            StatusText = $"Ошибка открытия файла: {ex.Message}";
            if (!isRestoreOnStartup)
            {
                _dialogService.ShowError("Ошибка открытия книги", ex.Message);
            }
            else
            {
                BannerMessage = $"Не удалось восстановить последнюю книгу: {ex.Message}";
                IsBannerError = false;
            }
        }
        catch (Exception ex)
        {
            _logger.Error($"Неожиданная ошибка при загрузке книги: {ex.Message}", ex);
            StatusText = "Произошла непредвиденная ошибка при открытии книги.";
            if (!isRestoreOnStartup)
            {
                _dialogService.ShowError("Ошибка открытия книги", $"Не удалось открыть файл:\n{ex.Message}");
            }
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void ApplyLoadedDocument(BookDocument document, bool isRestoreOnStartup)
    {
        _currentDocument = document;

        var storageKey = document.GetStorageKey();
        _settings.BookPositions.TryGetValue(storageKey, out var savedPosition);

        if (savedPosition is null
            && isRestoreOnStartup
            && string.Equals(_settings.LastBookPath, document.SourcePath, StringComparison.OrdinalIgnoreCase))
        {
            savedPosition = new ReadingPosition
            {
                SourcePath = document.SourcePath,
                ArchiveEntryName = document.ArchiveEntryName,
                SourceEncodingName = document.SourceEncodingName,
                BlockIndex = _settings.LastBlockIndex
            };
        }

        var validation = ReadingPositionValidator.Validate(document, savedPosition);
        var restoredBlockIndex = validation.ResolvedBlockIndex;

        Blocks.Clear();
        foreach (var block in document.Blocks)
        {
            Blocks.Add(new BookBlockViewModel(block));
        }

        Chapters.Clear();
        foreach (var chapter in document.Chapters)
        {
            Chapters.Add(chapter);
        }

        BookTitle = document.Title;
        BookAuthors = document.Authors.Count > 0 ? string.Join(", ", document.Authors) : string.Empty;

        var details = new List<string> { Path.GetFileName(document.SourcePath) };
        if (!string.IsNullOrWhiteSpace(document.ArchiveEntryName))
        {
            details.Add($"архив: {Path.GetFileName(document.ArchiveEntryName)}");
        }

        if (!string.IsNullOrWhiteSpace(document.SourceEncodingName))
        {
            details.Add($"кодировка: {document.SourceEncodingName}");
        }

        if (document.NotesBlocks.Count > 0)
        {
            details.Add($"примечаний исключено из основного потока: {document.NotesBlocks.Count}");
        }

        BookSourceSummary = string.Join(" · ", details);

        OnPropertyChanged(nameof(HasBook));
        OnPropertyChanged(nameof(HasChapters));
        RebuildSearchMatches();
        Bookmarks.Clear();
        SelectedBookmark = null;
        OnPropertyChanged(nameof(HasBookmarks));
        _ = LoadBookmarksAsync(document);

        // Загружаем документ в контроллер с сохранённым абзацем — озвучивание НЕ запускаем автоматически!
        _playbackController?.LoadDocument(document, restoredBlockIndex);

        _activeBlockIndex = -1;
        ActiveBlockIndex = restoredBlockIndex;

        if (restoredBlockIndex >= 0 && restoredBlockIndex < Blocks.Count)
        {
            SelectedBlock = Blocks[restoredBlockIndex];
        }

        if (!string.IsNullOrWhiteSpace(validation.WarningMessage))
        {
            BannerMessage = validation.WarningMessage;
            IsBannerError = false;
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

        _logger.Info($"Открыта книга: формат={Path.GetExtension(document.SourcePath)}, блоков={document.Blocks.Count}, стартовый блок={restoredBlockIndex}.");
    }

    private void RebuildSearchMatches()
    {
        _searchMatches = _currentDocument is null || string.IsNullOrWhiteSpace(SearchQuery)
            ? Array.Empty<BookTextSearchMatch>()
            : BookTextSearch.Find(_currentDocument, SearchQuery);
        _currentSearchMatchIndex = -1;
        OnPropertyChanged(nameof(SearchResultText));
        FindNextCommand.NotifyCanExecuteChanged();
        FindPreviousCommand.NotifyCanExecuteChanged();
    }

    private void ExecuteFindNext()
    {
        NavigateToSearchMatch(BookTextSearch.FindNext(_searchMatches, _currentSearchMatchIndex));
    }

    private void ExecuteFindPrevious()
    {
        NavigateToSearchMatch(BookTextSearch.FindPrevious(_searchMatches, _currentSearchMatchIndex));
    }

    private void NavigateToSearchMatch(BookTextSearchMatch? match)
    {
        if (match is null || match.BlockIndex < 0 || match.BlockIndex >= Blocks.Count)
            return;

        _currentSearchMatchIndex = Array.IndexOf(_searchMatches.ToArray(), match);
        SelectedBlock = Blocks[match.BlockIndex];
        OnPropertyChanged(nameof(SearchResultText));
        // Search highlights text only; it does not change the playback position.
        SearchMatchSelected?.Invoke(this, match);
    }

    private async Task LoadBookmarksAsync(BookDocument document)
    {
        try
        {
            var saved = await _bookmarkStore.LoadForBookAsync(document.GetStorageKey()).ConfigureAwait(false);
            var items = saved.Select(bookmark =>
            {
                var resolution = BookmarkAnchorResolver.Resolve(document, bookmark);
                return new BookmarkViewModel(bookmark, resolution.BlockIndex, resolution.Message);
            }).ToArray();

            _dispatcher.Post(() =>
            {
                if (_disposed || _currentDocument is null
                    || !string.Equals(_currentDocument.GetStorageKey(), document.GetStorageKey(), StringComparison.OrdinalIgnoreCase))
                    return;

                Bookmarks.Clear();
                foreach (var item in items)
                    Bookmarks.Add(item);
                OnPropertyChanged(nameof(HasBookmarks));
                if (Bookmarks.Count > 0)
                    SelectedBookmark = Bookmarks[0];
            });
        }
        catch (Exception ex)
        {
            _logger.Warning($"\u041d\u0435 \u0443\u0434\u0430\u043b\u043e\u0441\u044c \u0437\u0430\u0433\u0440\u0443\u0437\u0438\u0442\u044c \u0437\u0430\u043a\u043b\u0430\u0434\u043a\u0438: {ex.Message}");
        }
    }

    public BookmarkViewModel? CreateBookmark(string title, string? note)
    {
        if (_currentDocument is null || Blocks.Count == 0 || string.IsNullOrWhiteSpace(title))
            return null;

        var blockIndex = SelectedBlock?.Index ?? ActiveBlockIndex;
        if (blockIndex < 0 || blockIndex >= _currentDocument.Blocks.Count)
            return null;

        var bookmark = BookBookmark.Create(_currentDocument, blockIndex, title, note);
        var resolution = BookmarkAnchorResolver.Resolve(_currentDocument, bookmark);
        var item = new BookmarkViewModel(bookmark, resolution.BlockIndex, resolution.Message);
        Bookmarks.Add(item);
        SelectedBookmark = item;
        OnPropertyChanged(nameof(HasBookmarks));
        SaveBookmarksInBackground();
        return item;
    }

    public void UpdateBookmark(BookmarkViewModel? item, string title, string? note)
    {
        if (item is null || !Bookmarks.Contains(item) || string.IsNullOrWhiteSpace(title))
            return;

        var updated = item.Bookmark with
        {
            Title = title.Trim(),
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim()
        };
        var resolution = _currentDocument is null
            ? new BookmarkResolution(null, false, "Book is not open.")
            : BookmarkAnchorResolver.Resolve(_currentDocument, updated);
        item.UpdateBookmark(updated, resolution.BlockIndex, resolution.Message);
        SaveBookmarksInBackground();
    }

    public void DeleteBookmark(BookmarkViewModel? item)
    {
        if (item is null || !Bookmarks.Remove(item))
            return;

        if (ReferenceEquals(SelectedBookmark, item))
            SelectedBookmark = Bookmarks.FirstOrDefault();
        OnPropertyChanged(nameof(HasBookmarks));
        SaveBookmarksInBackground();
    }

    public void NavigateToBookmark(BookmarkViewModel? item)
    {
        if (item?.ResolvedBlockIndex is not int blockIndex
            || blockIndex < 0 || blockIndex >= Blocks.Count)
            return;

        // Bookmark navigation does not alter playback state or start speech.
        SelectedBlock = Blocks[blockIndex];
        ScrollToBlockRequested?.Invoke(this, blockIndex);
    }

    private void SaveBookmarksInBackground()
    {
        if (_currentDocument is null)
            return;

        var storageKey = _currentDocument.GetStorageKey();
        var snapshot = Bookmarks.Select(item => item.Bookmark).ToArray();

        // Каждая новая запись ждёт предыдущую: старый снимок не сможет затереть новый.
        lock (_bookmarkSaveSync)
        {
            _bookmarkSaveTask = SaveBookmarkSnapshotAsync(_bookmarkSaveTask, storageKey, snapshot);
        }
    }

    private async Task SaveBookmarkSnapshotAsync(
        Task previousSave,
        string storageKey,
        IReadOnlyList<BookBookmark> snapshot)
    {
        try
        {
            await previousSave.ConfigureAwait(false);
            await _bookmarkStore.SaveForBookAsync(storageKey, snapshot).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Warning($"Не удалось сохранить закладки: {ex.Message}");
        }
    }

    private void WaitForPendingBookmarkSaves()
    {
        Task pendingSave;
        lock (_bookmarkSaveSync)
        {
            pendingSave = _bookmarkSaveTask;
        }

        try
        {
            // Метод вызывается при закрытии окна; хранилище не захватывает UI-контекст.
            pendingSave.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _logger.Warning($"Не удалось завершить сохранение закладок при закрытии: {ex.Message}");
        }
    }

    private void LoadVoicesInternal(string? preferredVoiceName)
    {
        Voices.Clear();

        if (_speechEngine is null)
        {
            OnPropertyChanged(nameof(HasVoices));
            OnPropertyChanged(nameof(CanUseSpeech));
            UpdateVoiceBannerState();
            return;
        }

        try
        {
            var installedVoices = _speechEngine.GetInstalledVoices();
            foreach (var voice in installedVoices)
            {
                Voices.Add(voice);
            }

            _speechInitError = null;
        }
        catch (Exception ex)
        {
            _speechInitError = $"Не удалось получить список речевых голосов: {ex.Message}";
            _logger.Error(_speechInitError, ex);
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

            // Для Silero CIS-голосов LCID 0x419 (ru-RU) ставится и нерусским голосам,
            // поэтому сначала ищем явный русский голос Silero «(Russian)».
            match ??= Voices.FirstOrDefault(v =>
                string.Equals(v.Engine, "Piper", StringComparison.OrdinalIgnoreCase)
                && v.Id.Contains("mari", StringComparison.OrdinalIgnoreCase));

            match ??= Voices.FirstOrDefault(v =>
                (v.Id.Contains(@"TokenEnums\SileroTTS", StringComparison.OrdinalIgnoreCase)
                    || v.Description.Contains("Silero", StringComparison.OrdinalIgnoreCase))
                && v.Name.EndsWith("(Russian)", StringComparison.OrdinalIgnoreCase));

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
        if (!string.IsNullOrWhiteSpace(_speechInitError))
        {
            BannerMessage = $"{_speechInitError}\nПодробности и рекомендации доступны в окне «Диагностика».";
            IsBannerError = true;
            return;
        }

        if (Voices.Count == 0)
        {
            BannerMessage =
                "Речевые голоса не найдены. Проверьте установку SAPI5. Если вы только что установили Piper runtime, перезапустите BookSpeaker, затем нажмите «Обновить». Подробности — в окне «Диагностика».";
            IsBannerError = true;
            return;
        }

        if (IsBannerError)
        {
            BannerMessage = null;
            IsBannerError = false;
        }
    }

    private bool CanPlay() => HasBook && CanUseSpeech && !IsLoading;

    private void ExecutePlay()
    {
        if (_playbackController is null || !HasBook)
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
        if (_playbackController is null || SelectedBlock is null)
        {
            return;
        }

        _playbackController.PlayFrom(SelectedBlock.Index);
    }

    private bool CanPauseOrResume() =>
        _playbackController is not null
        && (PlaybackState == PlaybackState.Playing || PlaybackState == PlaybackState.Paused);

    private void ExecutePauseOrResume()
    {
        if (_playbackController is null)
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
    }

    private void ExecuteTogglePlayPauseShortcut()
    {
        if (_playbackController is null || !HasBook || !CanUseSpeech)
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
        _playbackController is not null
        && PlaybackState is PlaybackState.Playing or PlaybackState.Paused or PlaybackState.Stopping or PlaybackState.Error;

    private void ExecuteStop()
    {
        _playbackController?.Stop();
    }

    private bool CanNavigateBlocks() => HasBook && !IsLoading;

    private void ExecutePreviousBlock()
    {
        if (_playbackController is not null)
        {
            _playbackController.PreviousBlock();
        }
        else if (HasBook)
        {
            ActiveBlockIndex = Math.Max(0, ActiveBlockIndex - 1);
            PersistCurrentPosition();
        }
    }

    private void ExecuteNextBlock()
    {
        if (_playbackController is not null)
        {
            _playbackController.NextBlock();
        }
        else if (HasBook)
        {
            ActiveBlockIndex = Math.Min(Blocks.Count - 1, ActiveBlockIndex + 1);
            PersistCurrentPosition();
        }
    }

    private void JumpToChapter(BookChapter chapter)
    {
        if (!HasBook)
        {
            return;
        }

        var target = Math.Clamp(chapter.StartBlockIndex, 0, Blocks.Count - 1);
        if (_playbackController is not null && PlaybackState is PlaybackState.Playing or PlaybackState.Paused)
        {
            _playbackController.PlayFrom(target);
        }
        else
        {
            _playbackController?.LoadDocument(_currentDocument, target);
            ActiveBlockIndex = target;
            SelectedBlock = Blocks[target];
            PersistCurrentPosition();
        }
    }

    private void ExecuteSpeakTestPhrase()
    {
        if (_playbackController is null || !CanUseSpeech)
        {
            _dialogService.ShowWarning("Нет доступных голосов", SapiDiagnostics.NoVoicesInstruction);
            return;
        }

        StatusText = "Воспроизведение тестовой фразы...";
        _playbackController.SpeakTestPhrase(SapiDiagnostics.DefaultTestPhrase);
    }

    private void ExecuteRefreshVoices()
    {
        var previousName = SelectedVoice?.Id ?? _settings.SelectedVoiceId ?? _settings.SelectedVoiceName;
        _isInitializing = true;
        try
        {
            LoadVoicesInternal(previousName);
            if (_playbackController is not null && SelectedVoice is not null)
            {
                _playbackController.SetVoice(SelectedVoice.Id);
            }
        }
        finally
        {
            _isInitializing = false;
            RefreshCommandStates();
        }

        StatusText = Voices.Count > 0
            ? $"Обновлён список голосов: найдено {Voices.Count}."
            : "Речевые голоса не найдены.";
    }

    private void ExecuteShowDiagnostics()
    {
        var snapshot = SapiDiagnostics.Collect(
            Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly(),
            _paths.SettingsFilePath,
            _paths.LogsDirectory,
            Voices.ToList(),
            _speechInitError);

        _dialogService.ShowDiagnostics(snapshot);
    }

    private void OnPlaybackStateChanged(object? sender, PlaybackStateChangedEventArgs e)
    {
        _dispatcher.Post(() =>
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
                IsBannerError = true;
            }
            else if (HasBook)
            {
                var blockNum = Math.Clamp(snapshot.CurrentBlockIndex + 1, 1, Blocks.Count);
                StatusText = snapshot.State switch
                {
                    PlaybackState.Playing => $"Чтение: абзац {blockNum} из {Blocks.Count}",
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
                    PlaybackState.Idle => "Готово.",
                    _ => StatusText
                };
            }
        });
    }

    private void OnControllerBlockChanged(object? sender, CurrentBlockChangedEventArgs e)
    {
        _dispatcher.Post(() =>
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

    private void UpdateSelectedChapterFromBlock(int blockIndex)
    {
        if (Chapters.Count == 0)
        {
            return;
        }

        BookChapter? current = null;
        foreach (var chapter in Chapters)
        {
            if (chapter.StartBlockIndex <= blockIndex)
            {
                current = chapter;
            }
            else
            {
                break;
            }
        }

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

    private void UpdateProgressDisplay(int blockIndex)
    {
        if (_currentDocument is null || Blocks.Count == 0)
        {
            ProgressPercent = 0;
            ProgressText = "Позиция в тексте: 0%";
            return;
        }

        var percent = _currentDocument.CalculateTextPositionPercent(blockIndex);
        ProgressPercent = percent;
        ProgressText = $"Позиция в тексте: {percent:0.#}% (абзац {blockIndex + 1} из {Blocks.Count})";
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
            try
            {
                previousCts.Cancel();
            }
            catch
            {
                // Игнорируем отмену уже завершённого токена.
            }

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
                // Новое изменение настроек заменило отложенное сохранение.
            }
            catch (Exception ex)
            {
                _logger.Warning($"Не удалось сохранить настройки в фоне: {ex.Message}");
            }
        });
    }

    public void SaveOnWindowClosing(
        double width,
        double height,
        double left,
        double top,
        bool isMaximized)
    {
        try
        {
            _loadCts?.Cancel();
            _playbackController?.Stop();

            // Не закрываем приложение, пока последняя версия закладок не записана на диск.
            WaitForPendingBookmarkSaves();

            _settings.WindowWidth = width;
            _settings.WindowHeight = height;
            _settings.WindowLeft = left;
            _settings.WindowTop = top;
            _settings.IsWindowMaximized = isMaximized;
            _settings.SpeechRate = SpeechRate;
            _settings.Volume = Volume;
            _settings.ReadingFontSize = ReadingFontSize;
            _settings.Theme = IsDarkTheme ? "Dark" : "Light";
            _settings.SelectedVoiceId = SelectedVoice?.Id ?? _settings.SelectedVoiceId;
            _settings.SelectedVoiceName = SelectedVoice?.Name ?? _settings.SelectedVoiceName;

            if (_currentDocument is not null && ActiveBlockIndex >= 0)
            {
                RecordBookPositionInSettings(_currentDocument, ActiveBlockIndex);
            }

            _settingsStore.SaveSync(_settings);
            _logger.Info("Настройки и позиция чтения сохранены при закрытии приложения.");
        }
        catch (Exception ex)
        {
            _logger.Error($"Ошибка сохранения настроек при закрытии: {ex.Message}", ex);
        }
    }

    private static AppSettings CloneSettings(AppSettings source) =>
        new()
        {
            SelectedVoiceId = source.SelectedVoiceId,
            SelectedVoiceName = source.SelectedVoiceName,
            HasCompletedFirstRun = source.HasCompletedFirstRun,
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
        var pendingSave = Interlocked.Exchange(ref _saveSettingsCts, null);
        if (pendingSave is not null)
        {
            try { pendingSave.Cancel(); } catch { /* игнорируем */ }
            pendingSave.Dispose();
        }

        if (_playbackController is not null)
        {
            _playbackController.StateChanged -= OnPlaybackStateChanged;
            _playbackController.CurrentBlockChanged -= OnControllerBlockChanged;
            _playbackController.Dispose();
        }
    }
}
