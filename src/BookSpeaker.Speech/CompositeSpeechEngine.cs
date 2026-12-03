using BookSpeaker.Core.Models;
using BookSpeaker.Core.Speech;
using BookSpeaker.Core.Storage;

namespace BookSpeaker.Speech;

/// <summary>
/// Объединённый речевой движок, прозрачно совмещающий родные 64-разрядные (x64)
/// и 32-разрядные (x86 через процесс-посредник) голоса SAPI5.
/// </summary>
public sealed class CompositeSpeechEngine : ISpeechEngine
{
    private readonly object _sync = new();
    private readonly ISpeechEngine? _x64Engine;
    private readonly ISpeechEngine? _x86Engine;
    private readonly IDiagnosticLogger? _logger;
    private readonly Dictionary<string, ISpeechEngine> _voiceEngineMap = new(StringComparer.OrdinalIgnoreCase);

    private ISpeechEngine? _activeEngine;
    private string? _currentVoiceName;
    private int _rate;
    private int _volume = 100;
    private bool _disposed;

    public CompositeSpeechEngine(
        ISpeechEngine? x64Engine,
        ISpeechEngine? x86Engine,
        IDiagnosticLogger? logger = null)
    {
        if (x64Engine is null && x86Engine is null)
        {
            throw new ArgumentException("Должен быть доступен хотя бы один речевой движок (x64 или x86).");
        }

        _x64Engine = x64Engine;
        _x86Engine = x86Engine;
        _logger = logger;

        if (_x64Engine is not null)
        {
            _x64Engine.SpeakCompleted += OnInnerSpeakCompleted;
        }

        if (_x86Engine is not null)
        {
            _x86Engine.SpeakCompleted += OnInnerSpeakCompleted;
        }

        _activeEngine = _x64Engine ?? _x86Engine;
    }

    public event EventHandler<SpeechCompletedEventArgs>? SpeakCompleted;

    public bool HasX64Engine => _x64Engine is not null;
    public bool HasX86Engine => _x86Engine is not null;

    public string? CurrentVoiceName
    {
        get
        {
            lock (_sync)
            {
                return _currentVoiceName ?? _activeEngine?.CurrentVoiceName;
            }
        }
    }

    public int Rate
    {
        get
        {
            lock (_sync)
            {
                return _rate;
            }
        }
        set
        {
            lock (_sync)
            {
                _rate = Math.Clamp(value, -10, 10);
                if (_disposed)
                {
                    return;
                }

                TrySetRate(_x64Engine, _rate);
                TrySetRate(_x86Engine, _rate);
            }
        }
    }

    public int Volume
    {
        get
        {
            lock (_sync)
            {
                return _volume;
            }
        }
        set
        {
            lock (_sync)
            {
                _volume = Math.Clamp(value, 0, 100);
                if (_disposed)
                {
                    return;
                }

                TrySetVolume(_x64Engine, _volume);
                TrySetVolume(_x86Engine, _volume);
            }
        }
    }

    public IReadOnlyList<VoiceDescriptor> GetInstalledVoices()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            _voiceEngineMap.Clear();
            var combined = new List<VoiceDescriptor>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Сначала добавляем родные 64-разрядные голоса SAPI5.
            if (_x64Engine is not null)
            {
                try
                {
                    foreach (var voice in _x64Engine.GetInstalledVoices())
                    {
                        var tagged = voice with { Architecture = "x64" };
                        if (seenNames.Add(tagged.Name))
                        {
                            combined.Add(tagged);
                            _voiceEngineMap[tagged.Name] = _x64Engine;
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger?.Warning($"Ошибка чтения x64 голосов SAPI5: {ex.Message}");
                }
            }

            // 2. Затем добавляем 32-разрядные голоса из процесса-посредника (без дублирования уже найденных в x64).
            if (_x86Engine is not null)
            {
                try
                {
                    foreach (var voice in _x86Engine.GetInstalledVoices())
                    {
                        var tagged = voice with { Architecture = "x86" };
                        if (seenNames.Add(tagged.Name))
                        {
                            combined.Add(tagged);
                            _voiceEngineMap[tagged.Name] = _x86Engine;
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger?.Warning($"Ошибка чтения x86 голосов SAPI5: {ex.Message}");
                }
            }

            return combined;
        }
    }

    public void SelectVoice(string voiceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceName);

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_voiceEngineMap.Count == 0)
            {
                _ = GetInstalledVoices();
            }

            if (!_voiceEngineMap.TryGetValue(voiceName, out var targetEngine))
            {
                // Пробуем обновить карту голосов на случай нового установленного голоса.
                _ = GetInstalledVoices();
                if (!_voiceEngineMap.TryGetValue(voiceName, out targetEngine))
                {
                    throw new ArgumentException($"Голос «{voiceName}» не найден среди доступных голосов SAPI5 (x64 и x86).", nameof(voiceName));
                }
            }

            if (_activeEngine is not null && !ReferenceEquals(_activeEngine, targetEngine))
            {
                try
                {
                    _activeEngine.SpeakAsyncCancelAll();
                }
                catch
                {
                    // Безопасная очистка предыдущего движка.
                }
            }

            targetEngine.SelectVoice(voiceName);
            TrySetRate(targetEngine, _rate);
            TrySetVolume(targetEngine, _volume);

            _activeEngine = targetEngine;
            _currentVoiceName = voiceName;
        }
    }

    public SpeechPromptToken SpeakAsync(string text, long sessionId, int blockIndex, int chunkIndex)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_activeEngine is null)
            {
                throw new InvalidOperationException("Нет активного речевого движка SAPI5.");
            }

            return _activeEngine.SpeakAsync(text, sessionId, blockIndex, chunkIndex);
        }
    }

    public void SpeakAsyncCancelAll()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            TryCancel(_x64Engine);
            TryCancel(_x86Engine);
        }
    }

    public void Pause()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _activeEngine?.Pause();
        }
    }

    public void Resume()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _activeEngine?.Resume();
        }
    }

    private void OnInnerSpeakCompleted(object? sender, SpeechCompletedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        SpeakCompleted?.Invoke(this, e);
    }

    private static void TrySetRate(ISpeechEngine? engine, int rate)
    {
        if (engine is null)
        {
            return;
        }

        try
        {
            engine.Rate = rate;
        }
        catch
        {
            // Игнорируем ошибку установки скорости на неактивном движке.
        }
    }

    private static void TrySetVolume(ISpeechEngine? engine, int volume)
    {
        if (engine is null)
        {
            return;
        }

        try
        {
            engine.Volume = volume;
        }
        catch
        {
            // Игнорируем ошибку установки громкости на неактивном движке.
        }
    }

    private static void TryCancel(ISpeechEngine? engine)
    {
        if (engine is null)
        {
            return;
        }

        try
        {
            engine.SpeakAsyncCancelAll();
        }
        catch
        {
            // Игнорируем ошибку отмены.
        }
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
        }

        if (_x64Engine is not null)
        {
            _x64Engine.SpeakCompleted -= OnInnerSpeakCompleted;
            _x64Engine.Dispose();
        }

        if (_x86Engine is not null)
        {
            _x86Engine.SpeakCompleted -= OnInnerSpeakCompleted;
            _x86Engine.Dispose();
        }
    }
}
