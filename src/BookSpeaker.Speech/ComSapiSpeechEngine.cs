using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using BookSpeaker.Core.Models;
using BookSpeaker.Core.Speech;
using BookSpeaker.Core.Storage;
using BookSpeaker.Core.Text;

namespace BookSpeaker.Speech;

/// <summary>
/// Адаптер SAPI5 напрямую через COM-объект SAPI.SpVoice на выделенном STA-потоке.
/// </summary>
/// <remarks>
/// В отличие от System.Speech.Synthesis.SpeechSynthesizer (который с голосами Silero TTS SAPI5
/// часто выдаёт тишину), прямой COM SAPI.SpVoice корректно работает с голосами Silero
/// (Aidar, Baya, Kseniya, Eugene, Xenia и др.), Microsoft (Irina, Zira, David) и RHVoice.
/// Выделенный STA-поток гарантирует корректную работу COM и не блокирует UI WPF во время
/// первичной загрузки нейросетевых моделей Silero (~3–9 секунд).
/// </remarks>
public sealed class ComSapiSpeechEngine : ISpeechEngine
{
    // Флаги SpeechVoiceSpeakFlags (SAPI5).
    private const int SvsfAsync = 1;
    private const int SvsfPurgeBeforeSpeak = 2;
    private const int SvsfIsNotXml = 16;

    private const int PollIntervalMs = 60;
    private const long MinPollDelayAfterSpeakMs = 100;
    private static readonly TimeSpan StaCallTimeout = TimeSpan.FromSeconds(15);

    private readonly IDiagnosticLogger? _logger;
    private readonly ConcurrentQueue<Action> _queue = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly Thread _staThread;
    private readonly ManualResetEventSlim _initReady = new(false);

    // Поля ниже используются исключительно внутри _staThread.
    private dynamic? _voice;
    private readonly Dictionary<string, object> _tokensByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, object> _tokensById = new(StringComparer.OrdinalIgnoreCase);
    private SpeechPromptToken? _activeToken;
    private long _activeSpeakStartedTick;
    private bool _isPaused;
    private bool _pendingActiveSessionVolumeSync;

    private Exception? _initException;
    private volatile bool _stopRequested;
    private volatile bool _disposed;
    private long _cancelEpoch;
    private int _volumeUpdatePending;

    private string? _currentVoiceName;
    private int _rate;
    private int _volume = 100;

    public ComSapiSpeechEngine(IDiagnosticLogger? logger = null)
    {
        _logger = logger;

        _staThread = new Thread(StaThreadLoop)
        {
            Name = "BookSpeaker-SAPI5-STA",
            IsBackground = true
        };
        _staThread.SetApartmentState(ApartmentState.STA);
        _staThread.Start();

        if (!_initReady.Wait(StaCallTimeout))
        {
            Dispose();
            throw new TimeoutException("Таймаут инициализации COM SAPI.SpVoice.");
        }

        if (_initException is not null)
        {
            var ex = _initException;
            Dispose();
            throw new InvalidOperationException($"Не удалось инициализировать COM SAPI.SpVoice: {ex.Message}", ex);
        }
    }

    public event EventHandler<SpeechCompletedEventArgs>? SpeakCompleted;

    public string? CurrentVoiceName => Volatile.Read(ref _currentVoiceName);

    public int Rate
    {
        get => Volatile.Read(ref _rate);
        set
        {
            var clamped = Math.Clamp(value, -10, 10);
            Volatile.Write(ref _rate, clamped);
            if (_disposed)
            {
                return;
            }

            PostToSta(() =>
            {
                try
                {
                    if (_voice is not null)
                    {
                        _voice.Rate = clamped;
                    }
                }
                catch (Exception ex)
                {
                    _logger?.Warning($"Не удалось изменить скорость SAPI.SpVoice: {ex.Message}");
                }
            });
        }
    }

    public int Volume
    {
        get => Volatile.Read(ref _volume);
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            Volatile.Write(ref _volume, clamped);
            if (_disposed)
            {
                return;
            }

            // Коалесцируем быстрые перемещения ползунка: STA-поток всегда применит актуальное значение без очереди.
            if (Interlocked.Exchange(ref _volumeUpdatePending, 1) == 0)
            {
                PostToSta(ApplyVolumeOnSta);
            }
        }
    }

    public IReadOnlyList<VoiceDescriptor> GetInstalledVoices()
    {
        ThrowIfDisposed();
        return InvokeOnSta(EnumerateVoicesOnSta);
    }

    public void SelectVoice(string voiceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceName);
        ThrowIfDisposed();

        InvokeOnSta(() =>
        {
            if (_voice is null)
            {
                throw new InvalidOperationException("COM SAPI.SpVoice не инициализирован.");
            }

            if (_tokensByName.Count == 0)
            {
                _ = EnumerateVoicesOnSta();
            }

            if (!_tokensByName.TryGetValue(voiceName, out var token)
                && !_tokensById.TryGetValue(voiceName, out token))
            {
                _ = EnumerateVoicesOnSta();
                if (!_tokensByName.TryGetValue(voiceName, out token)
                    && !_tokensById.TryGetValue(voiceName, out token))
                {
                    throw new ArgumentException($"Голос SAPI5 «{voiceName}» не найден.", nameof(voiceName));
                }
            }

            // В SAPI5 смена голоса посреди активного синтеза не определена — сначала сбрасываем очередь.
            PurgeSpeechOnSta(emitCancelledEvent: false);

            _voice.Voice = token;
            _voice.Rate = Volatile.Read(ref _rate);
            ApplyVolumeOnSta();
            Volatile.Write(ref _currentVoiceName, voiceName);
            return true;
        });
    }

    public SpeechPromptToken SpeakAsync(string text, long sessionId, int blockIndex, int chunkIndex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ThrowIfDisposed();

        var token = new SpeechPromptToken(Guid.NewGuid(), sessionId, blockIndex, chunkIndex);
        var capturedEpoch = Volatile.Read(ref _cancelEpoch);
        var sanitized = SapiTextSanitizer.PrepareForSapi(text);

        PostToSta(() =>
        {
            if (_disposed || _stopRequested || Volatile.Read(ref _cancelEpoch) != capturedEpoch)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(sanitized))
            {
                EmitSpeakCompletedAsync(token, cancelled: false, error: null);
                return;
            }

            try
            {
                if (_voice is null)
                {
                    throw new InvalidOperationException("COM SAPI.SpVoice не инициализирован.");
                }

                // Снимаем паузу, если предыдущее чтение было остановлено в состоянии паузы.
                if (_isPaused)
                {
                    _voice.Resume();
                    _isPaused = false;
                }

                _voice.Rate = Volatile.Read(ref _rate);
                ApplyVolumeOnSta();

                // SVSFIsNotXML защищает от символов «<» в тексте книги.
                _voice.Speak(sanitized, SvsfAsync | SvsfPurgeBeforeSpeak | SvsfIsNotXml);
                _activeToken = token;
                _activeSpeakStartedTick = Environment.TickCount64;
            }
            catch (Exception ex)
            {
                _activeToken = null;
                EmitSpeakCompletedAsync(token, cancelled: false, error: ex);
            }
        });

        return token;
    }

    public void SpeakAsyncCancelAll()
    {
        if (_disposed)
        {
            return;
        }

        Interlocked.Increment(ref _cancelEpoch);
        PostToSta(() => PurgeSpeechOnSta(emitCancelledEvent: true));
    }

    public void Pause()
    {
        if (_disposed)
        {
            return;
        }

        PostToSta(() =>
        {
            if (_voice is null || _activeToken is null || _isPaused)
            {
                return;
            }

            try
            {
                // В SAPI5 Pause работает как счётчик, поэтому ставим паузу только один раз.
                _voice.Pause();
                _isPaused = true;
            }
            catch (Exception ex)
            {
                _logger?.Warning($"Ошибка паузы SAPI.SpVoice: {ex.Message}");
            }
        });
    }

    public void Resume()
    {
        if (_disposed)
        {
            return;
        }

        PostToSta(() =>
        {
            if (_voice is null || !_isPaused)
            {
                return;
            }

            try
            {
                _voice.Resume();
                _isPaused = false;
            }
            catch (Exception ex)
            {
                _logger?.Warning($"Ошибка возобновления SAPI.SpVoice: {ex.Message}");
            }
        });
    }

    private void StaThreadLoop()
    {
        try
        {
            var comType = Type.GetTypeFromProgID("SAPI.SpVoice", throwOnError: true)
                ?? throw new InvalidOperationException("COM-класс SAPI.SpVoice не зарегистрирован в Windows.");
            _voice = Activator.CreateInstance(comType)
                ?? throw new InvalidOperationException("Не удалось создать экземпляр SAPI.SpVoice.");
            _voice.Rate = Volatile.Read(ref _rate);
            ApplyVolumeOnSta();
        }
        catch (Exception ex)
        {
            _initException = ex;
            _initReady.Set();
            return;
        }

        _initReady.Set();

        try
        {
            while (!_stopRequested)
            {
                while (_queue.TryDequeue(out var workItem))
                {
                    if (_stopRequested)
                    {
                        break;
                    }

                    try
                    {
                        workItem();
                    }
                    catch (Exception ex)
                    {
                        _logger?.Warning($"Внутренняя ошибка операции STA SAPI.SpVoice: {ex.Message}");
                    }
                }

                if (_stopRequested)
                {
                    break;
                }

                PollSpeechCompletionOnSta();

                // WaitOne на STA-потоке в .NET также прокачивает COM STA-сообщения.
                _signal.WaitOne(PollIntervalMs);
            }
        }
        finally
        {
            CleanupComOnSta();
        }
    }

    private void PollSpeechCompletionOnSta()
    {
        if (_voice is null || _activeToken is null || _isPaused)
        {
            return;
        }

        if (Environment.TickCount64 - _activeSpeakStartedTick < MinPollDelayAfterSpeakMs)
        {
            return;
        }

        // Если при старте первой фразы аудиосессия процесса ещё не успела появиться,
        // применяем выбранную громкость сразу после её появления.
        if (_pendingActiveSessionVolumeSync)
        {
            var volume = Volatile.Read(ref _volume);
            if (ProcessAudioVolumeController.TrySetCurrentProcessVolume(volume, out var updatedActive) && updatedActive)
            {
                _pendingActiveSessionVolumeSync = false;
            }
        }

        bool done;
        try
        {
            done = (bool)_voice.WaitUntilDone(0);
        }
        catch (COMException ex)
        {
            var failed = _activeToken;
            _activeToken = null;
            EmitSpeakCompletedAsync(failed, cancelled: false, error: ex);
            return;
        }
        catch (Exception ex)
        {
            var failed = _activeToken;
            _activeToken = null;
            EmitSpeakCompletedAsync(failed, cancelled: false, error: ex);
            return;
        }

        if (done)
        {
            var completed = _activeToken;
            _activeToken = null;
            EmitSpeakCompletedAsync(completed, cancelled: false, error: null);
        }
    }

    private void ApplyVolumeOnSta()
    {
        Interlocked.Exchange(ref _volumeUpdatePending, 0);
        var clamped = Volatile.Read(ref _volume);

        // 1. Применяем громкость в реальном времени через Windows Core Audio (ISimpleAudioVolume).
        if (ProcessAudioVolumeController.TrySetCurrentProcessVolume(clamped, out var updatedActiveSession))
        {
            _pendingActiveSessionVolumeSync = !updatedActiveSession;

            // Держим SAPI.SpVoice.Volume = 100, чтобы избежать двойного ослабления сигнала.
            if (_voice is not null)
            {
                try
                {
                    _voice.Volume = 100;
                }
                catch (Exception ex)
                {
                    _logger?.Warning($"Не удалось установить базовую громкость SAPI.SpVoice: {ex.Message}");
                }
            }

            return;
        }

        // 2. Запасной вариант (если Core Audio недоступен): стандартная громкость SAPI5.
        _pendingActiveSessionVolumeSync = false;
        if (_voice is not null)
        {
            try
            {
                _voice.Volume = clamped;
            }
            catch (Exception ex)
            {
                _logger?.Warning($"Не удалось изменить громкость SAPI.SpVoice: {ex.Message}");
            }
        }
    }

    private void PurgeSpeechOnSta(bool emitCancelledEvent)
    {
        var cancelledToken = _activeToken;
        _activeToken = null;

        if (_voice is not null)
        {
            try
            {
                _voice.Speak("", SvsfPurgeBeforeSpeak);
                if (_isPaused)
                {
                    _voice.Resume();
                    _isPaused = false;
                }
            }
            catch (Exception ex)
            {
                _logger?.Warning($"Ошибка остановки SAPI.SpVoice: {ex.Message}");
                _isPaused = false;
            }
        }

        if (emitCancelledEvent && cancelledToken is not null)
        {
            EmitSpeakCompletedAsync(cancelledToken, cancelled: true, error: null);
        }
    }

    private IReadOnlyList<VoiceDescriptor> EnumerateVoicesOnSta()
    {
        if (_voice is null)
        {
            return Array.Empty<VoiceDescriptor>();
        }

        _tokensByName.Clear();
        _tokensById.Clear();

        var architecture = Environment.Is64BitProcess ? "x64" : "x86";
        var grouped = new List<(int GroupOrder, VoiceDescriptor Voice)>();

        dynamic voiceTokens = _voice.GetVoices();
        foreach (dynamic token in voiceTokens)
        {
            try
            {
                object? rawId = token.Id;
                object? rawName = token.GetDescription();
                string id = rawId?.ToString() ?? string.Empty;
                string name = rawName?.ToString() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var rawLanguage = TryGetTokenAttribute(token, "Language");
                var cultureName = ParseSapiLanguageToCulture(rawLanguage);
                var gender = TryGetTokenAttribute(token, "Gender");
                var age = TryGetTokenAttribute(token, "Age");
                var vendor = TryGetTokenAttribute(token, "Vendor");

                var isSilero = id.Contains(@"TokenEnums\SileroTTS", StringComparison.OrdinalIgnoreCase)
                    || vendor.Contains("Silero", StringComparison.OrdinalIgnoreCase);
                var isMicrosoft = name.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase);

                var groupOrder = isSilero ? 0 : isMicrosoft ? 1 : 2;
                var description = isSilero
                    ? "Silero TTS SAPI5"
                    : !string.IsNullOrWhiteSpace(vendor)
                        ? vendor
                        : name;

                _tokensByName[name] = token;
                if (!string.IsNullOrWhiteSpace(id))
                {
                    _tokensById[id] = token;
                }

                grouped.Add((groupOrder, new VoiceDescriptor(
                    Id: string.IsNullOrWhiteSpace(id) ? name : id,
                    Name: name,
                    CultureName: cultureName,
                    Gender: gender,
                    Age: age,
                    Description: description,
                    Enabled: true,
                    Architecture: architecture)));
            }
            catch (Exception ex)
            {
                _logger?.Warning($"Пропущен голос SAPI5 из-за ошибки чтения атрибутов: {ex.Message}");
            }
        }

        return grouped
            .OrderBy(item => item.GroupOrder)
            .ThenBy(item => item.Voice.Name, StringComparer.OrdinalIgnoreCase)
            .Select(item => item.Voice)
            .ToList();
    }

    private static string TryGetTokenAttribute(dynamic token, string attributeName)
    {
        try
        {
            object? raw = token.GetAttribute(attributeName);
            return raw?.ToString() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public static string ParseSapiLanguageToCulture(string? rawLanguage)
    {
        if (string.IsNullOrWhiteSpace(rawLanguage))
        {
            return string.Empty;
        }

        var parts = rawLanguage.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            if (int.TryParse(part, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var lcid) && lcid > 0)
            {
                try
                {
                    return CultureInfo.GetCultureInfo(lcid).Name;
                }
                catch (CultureNotFoundException)
                {
                    // Переходим к следующему коду языка.
                }
            }
        }

        return string.Empty;
    }

    private void CleanupComOnSta()
    {
        try
        {
            PurgeSpeechOnSta(emitCancelledEvent: false);
        }
        catch
        {
            // Игнорируем ошибки остановки при выходе.
        }

        _tokensByName.Clear();
        _tokensById.Clear();

        if (_voice is not null)
        {
            try
            {
                Marshal.FinalReleaseComObject((object)_voice);
            }
            catch
            {
                // Игнорируем ошибки освобождения COM при завершении.
            }

            _voice = null;
        }
    }

    private void EmitSpeakCompletedAsync(SpeechPromptToken token, bool cancelled, Exception? error)
    {
        var handler = SpeakCompleted;
        if (handler is null || _disposed)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                handler.Invoke(this, new SpeechCompletedEventArgs(token, cancelled, error));
            }
            catch (Exception ex)
            {
                _logger?.Warning($"Ошибка в обработчике SpeakCompleted: {ex.Message}");
            }
        });
    }

    private void PostToSta(Action action)
    {
        _queue.Enqueue(action);
        try
        {
            _signal.Set();
        }
        catch (ObjectDisposedException)
        {
            // Игнорируем гонку при завершении.
        }
    }

    private T InvokeOnSta<T>(Func<T> func)
    {
        if (Thread.CurrentThread == _staThread)
        {
            return func();
        }

        var done = new ManualResetEventSlim(false);
        T? result = default;
        Exception? captured = null;

        PostToSta(() =>
        {
            try
            {
                result = func();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                done.Set();
            }
        });

        using (done)
        {
            if (!done.Wait(StaCallTimeout))
            {
                throw new TimeoutException("Операция COM SAPI.SpVoice превысила таймаут ожидания.");
            }
        }

        if (captured is not null)
        {
            throw captured;
        }

        return result!;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Interlocked.Increment(ref _cancelEpoch);
        _stopRequested = true;

        try
        {
            _signal.Set();
        }
        catch
        {
            // Игнорируем.
        }

        // Ограниченное ожидание защищает от редкого зависания DLL_PROCESS_DETACH у silero_tts_ru_sapi.dll.
        if (_staThread.IsAlive && Thread.CurrentThread != _staThread)
        {
            _staThread.Join(millisecondsTimeout: 1500);
        }

        _initReady.Dispose();
        _signal.Dispose();
    }
}
