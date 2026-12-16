using BookSpeaker.Core.Models;
using BookSpeaker.Core.Speech;
using BookSpeaker.Core.Storage;

namespace BookSpeaker.Speech;

/// <summary>
/// Routes stable voice IDs to the corresponding speech engine (SAPI5 or Piper).
/// </summary>
public sealed class CompositeSpeechEngine : ISpeechEngine
{
    private readonly object _sync = new();
    private readonly IReadOnlyList<ISpeechEngine> _engines;
    private readonly IDiagnosticLogger? _logger;
    private readonly Dictionary<string, VoiceRoute> _routes = new(StringComparer.OrdinalIgnoreCase);

    private ISpeechEngine? _activeEngine;
    private string? _currentVoiceId;
    private string? _currentVoiceName;
    private int _rate;
    private int _volume = 100;
    private bool _disposed;

    public CompositeSpeechEngine(IEnumerable<ISpeechEngine> engines, IDiagnosticLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(engines);
        _engines = engines.Where(engine => engine is not null).Distinct().ToArray();
        if (_engines.Count == 0)
            throw new ArgumentException("At least one speech engine is required.", nameof(engines));

        _logger = logger;
        foreach (var engine in _engines)
            engine.SpeakCompleted += OnInnerSpeakCompleted;

        _activeEngine = _engines[0];
    }

    public event EventHandler<SpeechCompletedEventArgs>? SpeakCompleted;

    public IReadOnlyList<string> EngineNames => _engines
        .Select(engine => engine.GetType().Name)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public string? CurrentVoiceName
    {
        get
        {
            lock (_sync)
                return _currentVoiceName ?? _activeEngine?.CurrentVoiceName;
        }
    }

    public int Rate
    {
        get { lock (_sync) return _rate; }
        set
        {
            lock (_sync)
            {
                _rate = Math.Clamp(value, -10, 10);
                if (_disposed)
                    return;

                foreach (var engine in _engines)
                    TrySetRate(engine, _rate);
            }
        }
    }

    public int Volume
    {
        get { lock (_sync) return _volume; }
        set
        {
            lock (_sync)
            {
                _volume = Math.Clamp(value, 0, 100);
                if (_disposed)
                    return;

                // SAPI управляет громкостью общей аудиосессии процесса, Piper — своим WaveOut.
                // Меняем громкость только у активного движка, иначе регуляторы складываются.
                if (_activeEngine is not null)
                    TrySetVolume(_activeEngine, _volume);
            }
        }
    }

    public IReadOnlyList<VoiceDescriptor> GetInstalledVoices()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _routes.Clear();

            var combined = new List<VoiceDescriptor>();
            foreach (var engine in _engines)
            {
                try
                {
                    foreach (var voice in engine.GetInstalledVoices())
                    {
                        var publicId = string.IsNullOrWhiteSpace(voice.Id)
                            ? $"{voice.Engine}:{voice.Name}"
                            : voice.Id;

                        if (_routes.ContainsKey(publicId))
                            publicId = $"{voice.Engine}:{publicId}";

                        var descriptor = voice with { Id = publicId };
                        _routes[publicId] = new VoiceRoute(engine, voice.Id, descriptor);
                        combined.Add(descriptor);
                    }
                }
                catch (Exception ex)
                {
                    _logger?.Warning($"Could not enumerate voices from {engine.GetType().Name}: {ex.Message}");
                }
            }

            return combined;
        }
    }

    public void SelectVoice(string voiceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceId);

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_routes.Count == 0)
                _ = GetInstalledVoices();

            if (!_routes.TryGetValue(voiceId, out var route))
            {
                _ = GetInstalledVoices();
                if (!_routes.TryGetValue(voiceId, out route))
                {
                    var nameMatches = _routes.Values
                        .Where(item => string.Equals(item.Descriptor.Name, voiceId, StringComparison.OrdinalIgnoreCase))
                        .ToArray();

                    if (nameMatches.Length == 1)
                        route = nameMatches[0];
                    else
                        throw new ArgumentException($"Voice '{voiceId}' was not found or is ambiguous.", nameof(voiceId));
                }
            }

            // Сначала проверяем, что новый движок действительно принимает выбранный голос.
            route.Engine.SelectVoice(route.EngineVoiceId);

            if (_activeEngine is not null && !ReferenceEquals(_activeEngine, route.Engine))
            {
                TryCancel(_activeEngine);

                // Снимаем SAPI-громкость с общей аудиосессии до перехода на Piper.
                // Для Piper это также безопасно: старый движок больше не должен влиять на звук.
                TrySetVolume(_activeEngine, 100);
            }

            TrySetRate(route.Engine, _rate);
            TrySetVolume(route.Engine, _volume);

            _activeEngine = route.Engine;
            _currentVoiceId = route.Descriptor.Id;
            _currentVoiceName = route.Descriptor.Name;
        }
    }

    public SpeechPromptToken SpeakAsync(string text, long sessionId, int blockIndex, int chunkIndex)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_activeEngine is null)
                throw new InvalidOperationException("No active speech engine is available.");

            return _activeEngine.SpeakAsync(text, sessionId, blockIndex, chunkIndex);
        }
    }

    public void SpeakAsyncCancelAll()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            foreach (var engine in _engines)
                TryCancel(engine);
        }
    }

    public void Pause()
    {
        lock (_sync)
        {
            if (!_disposed)
                _activeEngine?.Pause();
        }
    }

    public void Resume()
    {
        lock (_sync)
        {
            if (!_disposed)
                _activeEngine?.Resume();
        }
    }

    private void OnInnerSpeakCompleted(object? sender, SpeechCompletedEventArgs args)
    {
        if (_disposed)
            return;

        SpeakCompleted?.Invoke(this, args);
    }

    private static void TrySetRate(ISpeechEngine engine, int rate)
    {
        try { engine.Rate = rate; }
        catch { }
    }

    private static void TrySetVolume(ISpeechEngine engine, int volume)
    {
        try { engine.Volume = volume; }
        catch { }
    }

    private static void TryCancel(ISpeechEngine engine)
    {
        try { engine.SpeakAsyncCancelAll(); }
        catch { }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        foreach (var engine in _engines)
        {
            engine.SpeakCompleted -= OnInnerSpeakCompleted;
            engine.Dispose();
        }
    }

    private sealed record VoiceRoute(
        ISpeechEngine Engine,
        string EngineVoiceId,
        VoiceDescriptor Descriptor);
}
