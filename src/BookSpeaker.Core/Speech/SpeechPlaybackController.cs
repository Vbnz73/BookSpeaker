using BookSpeaker.Core.Models;
using BookSpeaker.Core.Speech;
using BookSpeaker.Core.Storage;
using BookSpeaker.Core.Text;

namespace BookSpeaker.Speech;

/// <summary>
/// Потокобезопасный контроллер озвучивания книги.
/// Сериализует команды управления, озвучивает по одному блоку (с разбиением длинных абзацев на фрагменты)
/// и отбрасывает запоздалые события отменённых речевых заданий через идентификатор сессии и токен Prompt.
/// </summary>
public sealed class SpeechPlaybackController : ISpeechPlaybackController
{
    private readonly ISpeechEngine _engine;
    private readonly IDiagnosticLogger? _logger;
    private readonly int _maxChunkLength;
    private readonly object _sync = new();

    private BookDocument? _document;
    private PlaybackState _state = PlaybackState.Idle;
    private int _currentBlockIndex;
    private int _currentChunkIndex;
    private IReadOnlyList<SpeechChunk> _currentChunks = Array.Empty<SpeechChunk>();
    private string? _lastErrorMessage;

    private long _sessionId;
    private SpeechPromptToken? _activePrompt;
    private bool _isSpeakingTestPhrase;
    private bool _needsRestartOnResume;
    private bool _disposed;

    public SpeechPlaybackController(
        ISpeechEngine engine,
        IDiagnosticLogger? logger = null,
        int maxChunkLength = TextChunker.DefaultMaxChunkLength)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _logger = logger;
        _maxChunkLength = maxChunkLength;
        _engine.SpeakCompleted += OnEngineSpeakCompleted;
    }

    public event EventHandler<PlaybackStateChangedEventArgs>? StateChanged;
    public event EventHandler<CurrentBlockChangedEventArgs>? CurrentBlockChanged;

    public PlaybackState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public int CurrentBlockIndex
    {
        get
        {
            lock (_sync)
            {
                return _currentBlockIndex;
            }
        }
    }

    public string? LastErrorMessage
    {
        get
        {
            lock (_sync)
            {
                return _lastErrorMessage;
            }
        }
    }

    public BookDocument? CurrentDocument
    {
        get
        {
            lock (_sync)
            {
                return _document;
            }
        }
    }

    public void LoadDocument(BookDocument? document, int initialBlockIndex = 0)
    {
        PlaybackSnapshot snapshot;
        int resolvedBlock;

        lock (_sync)
        {
            ThrowIfDisposed();

            CancelActiveUtteranceLocked();

            _document = document;
            _lastErrorMessage = null;
            _isSpeakingTestPhrase = false;
            _needsRestartOnResume = false;
            _currentChunks = Array.Empty<SpeechChunk>();
            _currentChunkIndex = 0;

            if (document is null || document.Blocks.Count == 0)
            {
                _currentBlockIndex = 0;
            }
            else
            {
                _currentBlockIndex = Math.Clamp(initialBlockIndex, 0, document.Blocks.Count - 1);
            }

            _state = PlaybackState.Idle;
            resolvedBlock = _currentBlockIndex;
            snapshot = CreateSnapshotLocked();
        }

        _logger?.Info($"Документ загружен в контроллер: блоков={document?.Blocks.Count ?? 0}, начальный блок={resolvedBlock}.");
        RaiseBlockChanged(resolvedBlock);
        RaiseStateChanged(snapshot);
    }

    public void PlayFrom(int blockIndex)
    {
        PlaybackSnapshot snapshot;
        int? changedBlock = null;

        lock (_sync)
        {
            ThrowIfDisposed();

            if (_document is null || _document.Blocks.Count == 0)
            {
                return;
            }

            var targetIndex = Math.Clamp(blockIndex, 0, _document.Blocks.Count - 1);
            if (!TryStartBlockFromBeginningLocked(targetIndex, out var startedIndex))
            {
                _state = PlaybackState.Idle;
                snapshot = CreateSnapshotLocked();
            }
            else
            {
                changedBlock = startedIndex;
                snapshot = CreateSnapshotLocked();
            }
        }

        if (changedBlock.HasValue)
        {
            RaiseBlockChanged(changedBlock.Value);
        }

        RaiseStateChanged(snapshot);
    }

    public void Pause()
    {
        PlaybackSnapshot? snapshot = null;

        lock (_sync)
        {
            ThrowIfDisposed();

            if (_state != PlaybackState.Playing)
            {
                return;
            }

            try
            {
                _engine.Pause();
                _state = PlaybackState.Paused;
                snapshot = CreateSnapshotLocked();
            }
            catch (Exception ex)
            {
                TransitionToErrorLocked($"Не удалось поставить озвучивание на паузу: {ex.Message}", ex);
                snapshot = CreateSnapshotLocked();
            }
        }

        if (snapshot is not null)
        {
            RaiseStateChanged(snapshot);
        }
    }

    public void Resume()
    {
        PlaybackSnapshot? snapshot = null;
        int? changedBlock = null;

        lock (_sync)
        {
            ThrowIfDisposed();

            if (_state != PlaybackState.Paused)
            {
                return;
            }

            if (_needsRestartOnResume)
            {
                _needsRestartOnResume = false;
                if (_document is not null && _document.Blocks.Count > 0)
                {
                    if (TryStartBlockFromBeginningLocked(_currentBlockIndex, out var startedIndex))
                    {
                        changedBlock = startedIndex;
                    }
                    else
                    {
                        _state = PlaybackState.Idle;
                    }
                }
                else
                {
                    _state = PlaybackState.Idle;
                }

                snapshot = CreateSnapshotLocked();
            }
            else
            {
                try
                {
                    _engine.Resume();
                    _state = PlaybackState.Playing;
                    snapshot = CreateSnapshotLocked();
                }
                catch (Exception ex)
                {
                    TransitionToErrorLocked($"Не удалось возобновить озвучивание: {ex.Message}", ex);
                    snapshot = CreateSnapshotLocked();
                }
            }
        }

        if (changedBlock.HasValue)
        {
            RaiseBlockChanged(changedBlock.Value);
        }

        if (snapshot is not null)
        {
            RaiseStateChanged(snapshot);
        }
    }

    public void Stop()
    {
        PlaybackSnapshot? stoppingSnapshot = null;
        PlaybackSnapshot? idleSnapshot = null;

        lock (_sync)
        {
            ThrowIfDisposed();

            if (_state is PlaybackState.Idle && _activePrompt is null && !_isSpeakingTestPhrase)
            {
                return;
            }

            // Явная семантика «Стоп»: сохраняем текущий _currentBlockIndex;
            // следующее чтение начнётся с начала этого абзаца (chunk 0).
            var wasActive = _state is PlaybackState.Playing or PlaybackState.Paused or PlaybackState.Stopping;
            if (wasActive)
            {
                _state = PlaybackState.Stopping;
                stoppingSnapshot = CreateSnapshotLocked();
            }

            CancelActiveUtteranceLocked();
            _isSpeakingTestPhrase = false;
            _needsRestartOnResume = false;
            _currentChunks = Array.Empty<SpeechChunk>();
            _currentChunkIndex = 0;
            _lastErrorMessage = null;
            _state = PlaybackState.Idle;
            idleSnapshot = CreateSnapshotLocked();
        }

        if (stoppingSnapshot is not null)
        {
            RaiseStateChanged(stoppingSnapshot);
        }

        if (idleSnapshot is not null)
        {
            RaiseStateChanged(idleSnapshot);
        }
    }

    public void NextBlock()
    {
        PlaybackSnapshot? snapshot = null;
        int? changedBlock = null;

        lock (_sync)
        {
            ThrowIfDisposed();

            if (_document is null || _document.Blocks.Count == 0)
            {
                return;
            }

            var targetIndex = Math.Min(_currentBlockIndex + 1, _document.Blocks.Count - 1);
            var wasActive = _state is PlaybackState.Playing or PlaybackState.Paused;

            if (wasActive)
            {
                if (TryStartBlockFromBeginningLocked(targetIndex, out var startedIndex))
                {
                    changedBlock = startedIndex;
                }
                else
                {
                    _state = PlaybackState.Idle;
                }
            }
            else
            {
                _currentBlockIndex = targetIndex;
                _currentChunks = Array.Empty<SpeechChunk>();
                _currentChunkIndex = 0;
                changedBlock = _currentBlockIndex;
            }

            snapshot = CreateSnapshotLocked();
        }

        if (changedBlock.HasValue)
        {
            RaiseBlockChanged(changedBlock.Value);
        }

        if (snapshot is not null)
        {
            RaiseStateChanged(snapshot);
        }
    }

    public void PreviousBlock()
    {
        PlaybackSnapshot? snapshot = null;
        int? changedBlock = null;

        lock (_sync)
        {
            ThrowIfDisposed();

            if (_document is null || _document.Blocks.Count == 0)
            {
                return;
            }

            var targetIndex = Math.Max(_currentBlockIndex - 1, 0);
            var wasActive = _state is PlaybackState.Playing or PlaybackState.Paused;

            if (wasActive)
            {
                if (TryStartBlockFromBeginningLocked(targetIndex, out var startedIndex))
                {
                    changedBlock = startedIndex;
                }
                else
                {
                    _state = PlaybackState.Idle;
                }
            }
            else
            {
                _currentBlockIndex = targetIndex;
                _currentChunks = Array.Empty<SpeechChunk>();
                _currentChunkIndex = 0;
                changedBlock = _currentBlockIndex;
            }

            snapshot = CreateSnapshotLocked();
        }

        if (changedBlock.HasValue)
        {
            RaiseBlockChanged(changedBlock.Value);
        }

        if (snapshot is not null)
        {
            RaiseStateChanged(snapshot);
        }
    }

    public void SetVoice(string voiceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceName);

        PlaybackSnapshot? snapshot = null;
        int? changedBlock = null;

        lock (_sync)
        {
            ThrowIfDisposed();

            var wasPlaying = _state == PlaybackState.Playing && !_isSpeakingTestPhrase;
            var wasPaused = _state == PlaybackState.Paused && !_isSpeakingTestPhrase;
            var wasTestPhrase = _isSpeakingTestPhrase;

            if (wasPlaying || wasPaused || wasTestPhrase)
            {
                CancelActiveUtteranceLocked();
            }

            var selectSucceeded = true;
            try
            {
                _engine.SelectVoice(voiceName);
            }
            catch (Exception ex)
            {
                selectSucceeded = false;
                TransitionToErrorLocked($"Не удалось выбрать голос «{voiceName}»: {ex.Message}", ex);
                snapshot = CreateSnapshotLocked();
            }

            if (selectSucceeded)
            {
                if (wasPlaying && _document is not null && _document.Blocks.Count > 0)
                {
                    // Смена голоса во время чтения безопасно перезапускает текущий абзац с начала.
                    if (TryStartBlockFromBeginningLocked(_currentBlockIndex, out var startedIndex))
                    {
                        changedBlock = startedIndex;
                    }
                    else
                    {
                        _state = PlaybackState.Idle;
                    }

                    snapshot = CreateSnapshotLocked();
                }
                else if (wasPaused)
                {
                    _needsRestartOnResume = true;
                    _currentChunks = Array.Empty<SpeechChunk>();
                    _currentChunkIndex = 0;
                    snapshot = CreateSnapshotLocked();
                }
                else if (wasTestPhrase || _state == PlaybackState.Error)
                {
                    _isSpeakingTestPhrase = false;
                    _lastErrorMessage = null;
                    _state = PlaybackState.Idle;
                    snapshot = CreateSnapshotLocked();
                }
            }
        }

        if (changedBlock.HasValue)
        {
            RaiseBlockChanged(changedBlock.Value);
        }

        if (snapshot is not null)
        {
            RaiseStateChanged(snapshot);
        }
    }

    public void SetRate(int rate)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _engine.Rate = Math.Clamp(rate, -10, 10);
        }
    }

    public void SetVolume(int volume)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _engine.Volume = Math.Clamp(volume, 0, 100);
        }
    }

    public void SpeakTestPhrase(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        PlaybackSnapshot snapshot;

        lock (_sync)
        {
            ThrowIfDisposed();

            CancelActiveUtteranceLocked();
            _isSpeakingTestPhrase = true;
            _needsRestartOnResume = false;
            _lastErrorMessage = null;

            _currentChunks = TextChunker.SplitBlock(-1, text.Trim(), _maxChunkLength);
            _currentChunkIndex = 0;
            if (_currentChunks.Count == 0)
            {
                _isSpeakingTestPhrase = false;
                _state = PlaybackState.Idle;
            }
            else
            {
                SpeakCurrentChunkLocked();
            }

            snapshot = CreateSnapshotLocked();
        }

        RaiseStateChanged(snapshot);
    }

    private void OnEngineSpeakCompleted(object? sender, SpeechCompletedEventArgs e)
    {
        PlaybackSnapshot? snapshot = null;
        int? changedBlock = null;

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            // Игнорируем запоздалые события отменённого воспроизведения через SessionId и PromptToken.
            if (e.PromptToken.SessionId != _sessionId)
            {
                return;
            }

            if (_activePrompt is null || e.PromptToken.TokenId != _activePrompt.TokenId)
            {
                return;
            }

            _activePrompt = null;

            if (e.Error is not null)
            {
                _isSpeakingTestPhrase = false;
                TransitionToErrorLocked($"Ошибка синтеза речи: {e.Error.Message}", e.Error);
                snapshot = CreateSnapshotLocked();
            }
            else if (e.Cancelled)
            {
                _isSpeakingTestPhrase = false;
                if (_state == PlaybackState.Stopping)
                {
                    _state = PlaybackState.Idle;
                    snapshot = CreateSnapshotLocked();
                }
            }
            else if (_isSpeakingTestPhrase)
            {
                // Быстрое чтение и тестовая фраза проходят через то же разбиение,
                // что и обычные абзацы книги.
                var nextChunkIndex = _currentChunkIndex + 1;
                if (nextChunkIndex < _currentChunks.Count)
                {
                    _currentChunkIndex = nextChunkIndex;
                    SpeakCurrentChunkLocked();
                }
                else
                {
                    _isSpeakingTestPhrase = false;
                    _currentChunks = Array.Empty<SpeechChunk>();
                    _currentChunkIndex = 0;
                    _state = PlaybackState.Idle;
                }
                snapshot = CreateSnapshotLocked();
            }
            else if (_state == PlaybackState.Playing && _document is not null)
            {
                // 1. Следующий фрагмент текущего абзаца (если абзац был разбит на части).
                var nextChunkIndex = _currentChunkIndex + 1;
                if (nextChunkIndex < _currentChunks.Count)
                {
                    _currentChunkIndex = nextChunkIndex;
                    SpeakCurrentChunkLocked();
                    snapshot = CreateSnapshotLocked();
                }
                else
                {
                    // 2. Следующий непустой абзац книги.
                    var nextBlockIndex = _currentBlockIndex + 1;
                    if (nextBlockIndex < _document.Blocks.Count
                        && TryStartNextSpeakableBlockLocked(nextBlockIndex, out var startedBlockIndex))
                    {
                        changedBlock = startedBlockIndex;
                        snapshot = CreateSnapshotLocked();
                    }
                    else
                    {
                        // 3. Достигнут конец книги.
                        _state = PlaybackState.Idle;
                        _currentChunks = Array.Empty<SpeechChunk>();
                        _currentChunkIndex = 0;
                        snapshot = CreateSnapshotLocked();
                    }
                }
            }
        }

        if (changedBlock.HasValue)
        {
            RaiseBlockChanged(changedBlock.Value);
        }

        if (snapshot is not null)
        {
            RaiseStateChanged(snapshot);
        }
    }

    private bool TryStartBlockFromBeginningLocked(int startBlockIndex, out int startedBlockIndex)
    {
        CancelActiveUtteranceLocked();
        _isSpeakingTestPhrase = false;
        _needsRestartOnResume = false;
        _lastErrorMessage = null;

        return TryStartNextSpeakableBlockLocked(startBlockIndex, out startedBlockIndex);
    }

    private bool TryStartNextSpeakableBlockLocked(int startBlockIndex, out int startedBlockIndex)
    {
        startedBlockIndex = _currentBlockIndex;
        if (_document is null || _document.Blocks.Count == 0)
        {
            return false;
        }

        for (var idx = Math.Max(0, startBlockIndex); idx < _document.Blocks.Count; idx++)
        {
            var chunks = TextChunker.SplitBlock(idx, _document.Blocks[idx].Text, _maxChunkLength);
            if (chunks.Count == 0)
            {
                continue;
            }

            _currentBlockIndex = idx;
            _currentChunks = chunks;
            _currentChunkIndex = 0;
            startedBlockIndex = idx;
            SpeakCurrentChunkLocked();
            return true;
        }

        return false;
    }

    private void SpeakCurrentChunkLocked()
    {
        var chunk = _currentChunks[_currentChunkIndex];
        var sessionId = ++_sessionId;

        try
        {
            _activePrompt = _engine.SpeakAsync(chunk.Text, sessionId, chunk.BlockIndex, chunk.ChunkIndex);
            _state = PlaybackState.Playing;
        }
        catch (Exception ex)
        {
            TransitionToErrorLocked($"Не удалось запустить синтез речи: {ex.Message}", ex);
        }
    }

    private void CancelActiveUtteranceLocked()
    {
        ++_sessionId;
        _activePrompt = null;

        try
        {
            _engine.SpeakAsyncCancelAll();
        }
        catch (Exception ex)
        {
            _logger?.Warning($"Ошибка при отмене текущей речи: {ex.Message}");
        }
    }

    private void TransitionToErrorLocked(string message, Exception? exception)
    {
        ++_sessionId;
        _activePrompt = null;
        _state = PlaybackState.Error;
        _lastErrorMessage = message;
        _logger?.Error(message, exception);
    }

    private PlaybackSnapshot CreateSnapshotLocked() =>
        new(
            State: _state,
            CurrentBlockIndex: _currentBlockIndex,
            CurrentChunkIndex: _currentChunkIndex,
            TotalChunksInCurrentBlock: _currentChunks.Count,
            ErrorMessage: _lastErrorMessage);

    private void RaiseStateChanged(PlaybackSnapshot snapshot)
    {
        StateChanged?.Invoke(this, new PlaybackStateChangedEventArgs(snapshot));
    }

    private void RaiseBlockChanged(int blockIndex)
    {
        CurrentBlockChanged?.Invoke(this, new CurrentBlockChangedEventArgs(blockIndex));
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _engine.SpeakCompleted -= OnEngineSpeakCompleted;
            CancelActiveUtteranceLocked();
            _state = PlaybackState.Idle;
        }

        _engine.Dispose();
    }
}
