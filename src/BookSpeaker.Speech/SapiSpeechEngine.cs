using System.Speech.Synthesis;
using BookSpeaker.Core.Models;
using BookSpeaker.Core.Speech;

namespace BookSpeaker.Speech;

/// <summary>
/// Адаптер локального синтезатора речи Windows SAPI5 через System.Speech.
/// </summary>
public sealed class SapiSpeechEngine : ISpeechEngine
{
    private readonly object _sync = new();
    private readonly SpeechSynthesizer _synthesizer;
    private readonly Dictionary<Prompt, SpeechPromptToken> _promptMap = new();
    private int _volume = 100;
    private bool _isPaused;
    private bool _disposed;

    public SapiSpeechEngine()
    {
        _synthesizer = new SpeechSynthesizer();
        try
        {
            _synthesizer.SetOutputToDefaultAudioDevice();
        }
        catch (Exception ex)
        {
            _synthesizer.Dispose();
            throw new InvalidOperationException(
                "Не удалось подключить устройство вывода звука для синтезатора речи SAPI5. Проверьте наличие активного аудиоустройства в Windows.",
                ex);
        }

        _synthesizer.SpeakCompleted += OnSynthesizerSpeakCompleted;
    }

    public event EventHandler<SpeechCompletedEventArgs>? SpeakCompleted;

    public string? CurrentVoiceName
    {
        get
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return null;
                }

                try
                {
                    return _synthesizer.Voice?.Name;
                }
                catch
                {
                    return null;
                }
            }
        }
    }

    public int Rate
    {
        get
        {
            lock (_sync)
            {
                return _disposed ? 0 : _synthesizer.Rate;
            }
        }
        set
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _synthesizer.Rate = Math.Clamp(value, -10, 10);
            }
        }
    }

    public int Volume
    {
        get
        {
            lock (_sync)
            {
                return _disposed ? 100 : _volume;
            }
        }
        set
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _volume = Math.Clamp(value, 0, 100);
                if (ProcessAudioVolumeController.TrySetCurrentProcessVolume(_volume))
                {
                    _synthesizer.Volume = 100;
                }
                else
                {
                    _synthesizer.Volume = _volume;
                }
            }
        }
    }

    public IReadOnlyList<VoiceDescriptor> GetInstalledVoices()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var result = new List<VoiceDescriptor>();
            foreach (var installed in _synthesizer.GetInstalledVoices())
            {
                if (!installed.Enabled)
                {
                    continue;
                }

                var info = installed.VoiceInfo;
                result.Add(new VoiceDescriptor(
                    Id: info.Id ?? info.Name,
                    Name: info.Name,
                    CultureName: info.Culture?.Name ?? string.Empty,
                    Gender: info.Gender.ToString(),
                    Age: info.Age.ToString(),
                    Description: info.Description ?? string.Empty,
                    Enabled: installed.Enabled));
            }

            return result;
        }
    }

    public void SelectVoice(string voiceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceName);

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var installed = _synthesizer.GetInstalledVoices()
                .FirstOrDefault(item =>
                    string.Equals(item.VoiceInfo.Id, voiceName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.VoiceInfo.Name, voiceName, StringComparison.OrdinalIgnoreCase));

            if (installed is null)
                throw new ArgumentException($"SAPI5 voice '{voiceName}' was not found.", nameof(voiceName));

            _synthesizer.SelectVoice(installed.VoiceInfo.Name);
        }
    }

    public SpeechPromptToken SpeakAsync(string text, long sessionId, int blockIndex, int chunkIndex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            // В SAPI5 вызов SpeakAsync после Pause без Resume оставит речь в очереди на паузе.
            if (_isPaused)
            {
                _synthesizer.Resume();
                _isPaused = false;
            }

            var prompt = new Prompt(text);
            var token = new SpeechPromptToken(Guid.NewGuid(), sessionId, blockIndex, chunkIndex);
            _promptMap[prompt] = token;

            try
            {
                _synthesizer.SpeakAsync(prompt);
            }
            catch
            {
                _promptMap.Remove(prompt);
                throw;
            }

            return token;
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

            _synthesizer.SpeakAsyncCancelAll();
            if (_isPaused)
            {
                _synthesizer.Resume();
                _isPaused = false;
            }
        }
    }

    public void Pause()
    {
        lock (_sync)
        {
            if (_disposed || _isPaused)
            {
                return;
            }

            _synthesizer.Pause();
            _isPaused = true;
        }
    }

    public void Resume()
    {
        lock (_sync)
        {
            if (_disposed || !_isPaused)
            {
                return;
            }

            _synthesizer.Resume();
            _isPaused = false;
        }
    }

    private void OnSynthesizerSpeakCompleted(object? sender, System.Speech.Synthesis.SpeakCompletedEventArgs e)
    {
        SpeechPromptToken? token;
        lock (_sync)
        {
            if (_disposed || e.Prompt is null)
            {
                return;
            }

            if (!_promptMap.Remove(e.Prompt, out token))
            {
                return;
            }
        }

        SpeakCompleted?.Invoke(this, new SpeechCompletedEventArgs(token, e.Cancelled, e.Error));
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
            _synthesizer.SpeakCompleted -= OnSynthesizerSpeakCompleted;

            try
            {
                _synthesizer.SpeakAsyncCancelAll();
                if (_isPaused)
                {
                    _synthesizer.Resume();
                    _isPaused = false;
                }
            }
            catch
            {
                // Освобождение ресурсов не должно выбрасывать исключение.
            }

            _promptMap.Clear();
            _synthesizer.Dispose();
        }
    }
}
