using System.Diagnostics;
using System.Text;
using BookSpeaker.Core.Models;
using BookSpeaker.Core.Speech;
using BookSpeaker.Core.Storage;
using BookSpeaker.Core.Text;

namespace BookSpeaker.Speech.Linux;

/// <summary>
/// Кроссплатформенный локальный речевой движок для Linux (RHVoice, Piper TTS, eSpeak NG)
/// с потоковым воспроизведением PCM и регулировкой громкости/паузы в реальном времени.
/// </summary>
public sealed class LinuxSpeechEngine : ISpeechEngine
{
    private readonly object _sync = new();
    private readonly IDiagnosticLogger? _logger;
    private readonly ManualResetEventSlim _notPausedGate = new(initialState: true);

    private List<LinuxVoiceEntry> _voices = new();
    private LinuxVoiceEntry? _selectedVoice;
    private LinuxAudioPlayerInfo? _audioPlayer;

    private CancellationTokenSource? _activeSpeakCts;
    private Process? _activeSynthProcess;
    private Process? _activePlayerProcess;

    private int _rate;
    private int _volume = 100;
    private bool _isPaused;
    private bool _disposed;

    public LinuxSpeechEngine(IDiagnosticLogger? logger = null)
    {
        _logger = logger;
        _audioPlayer = LinuxTtsDiscovery.FindAudioPlayer();
        RefreshVoicesLocked();
    }

    public event EventHandler<SpeechCompletedEventArgs>? SpeakCompleted;

    public LinuxAudioPlayerInfo? AudioPlayer => _audioPlayer;

    public string? CurrentVoiceName
    {
        get
        {
            lock (_sync)
            {
                return _selectedVoice?.Descriptor.Name;
            }
        }
    }

    public int Rate
    {
        get => Volatile.Read(ref _rate);
        set => Volatile.Write(ref _rate, Math.Clamp(value, -10, 10));
    }

    public int Volume
    {
        get => Volatile.Read(ref _volume);
        set => Volatile.Write(ref _volume, Math.Clamp(value, 0, 100));
    }

    public IReadOnlyList<VoiceDescriptor> GetInstalledVoices()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _audioPlayer = LinuxTtsDiscovery.FindAudioPlayer();
            RefreshVoicesLocked();
            return _voices.Select(v => v.Descriptor).ToList();
        }
    }

    public void SelectVoice(string voiceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceName);

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var match = _voices.FirstOrDefault(v =>
                string.Equals(v.Descriptor.Name, voiceName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(v.Descriptor.Id, voiceName, StringComparison.OrdinalIgnoreCase));

            if (match is null)
            {
                RefreshVoicesLocked();
                match = _voices.FirstOrDefault(v =>
                    string.Equals(v.Descriptor.Name, voiceName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(v.Descriptor.Id, voiceName, StringComparison.OrdinalIgnoreCase));
            }

            if (match is null)
            {
                throw new ArgumentException($"Голос Linux TTS «{voiceName}» не найден.", nameof(voiceName));
            }

            _selectedVoice = match;
        }
    }

    public SpeechPromptToken SpeakAsync(string text, long sessionId, int blockIndex, int chunkIndex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        LinuxVoiceEntry? voice;
        LinuxAudioPlayerInfo? player;
        CancellationTokenSource cts;

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            CancelActiveLocked();

            if (_isPaused)
            {
                _isPaused = false;
                _notPausedGate.Set();
            }

            voice = _selectedVoice ?? _voices.FirstOrDefault();
            player = _audioPlayer ?? LinuxTtsDiscovery.FindAudioPlayer();
            _audioPlayer = player;

            cts = new CancellationTokenSource();
            _activeSpeakCts = cts;
        }

        var token = new SpeechPromptToken(Guid.NewGuid(), sessionId, blockIndex, chunkIndex);
        var preparedText = SapiTextSanitizer.PrepareForSapi(text);

        _ = Task.Run(() => RunSpeakPipeline(token, preparedText, voice, player, cts));

        return token;
    }

    public void SpeakAsyncCancelAll()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            CancelActiveLocked();
            if (_isPaused)
            {
                _isPaused = false;
                _notPausedGate.Set();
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

            _isPaused = true;
            _notPausedGate.Reset();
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

            _isPaused = false;
            _notPausedGate.Set();
        }
    }

    private void RunSpeakPipeline(
        SpeechPromptToken token,
        string text,
        LinuxVoiceEntry? voice,
        LinuxAudioPlayerInfo? player,
        CancellationTokenSource cts)
    {
        var ct = cts.Token;

        try
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                EmitCompleted(token, cancelled: false, error: null);
                return;
            }

            if (voice is null)
            {
                throw new InvalidOperationException(
                    "Не найдено ни одного локального голоса Linux TTS. Установите RHVoice (sudo apt install rhvoice rhvoice-russian) или eSpeak NG.");
            }

            if (player is null)
            {
                throw new InvalidOperationException(
                    "Не найдена утилита вывода звука (paplay, pw-play или aplay). Установите пакет pulseaudio-utils или alsa-utils.");
            }

            // 1. Синтезируем фрагмент в память (WAV или сырой 16-бит PCM для Piper).
            var rawAudio = SynthesizeAudio(voice, text, Volatile.Read(ref _rate), ct);
            ct.ThrowIfCancellationRequested();

            if (rawAudio.Length == 0)
            {
                EmitCompleted(token, cancelled: false, error: null);
                return;
            }

            int sampleRate;
            int channels;
            int dataOffset;

            if (voice.Backend == LinuxTtsBackendKind.Piper)
            {
                sampleRate = voice.DefaultSampleRate;
                channels = 1;
                dataOffset = 0;
            }
            else if (WavHeaderParser.TryParse(rawAudio, out var wav))
            {
                sampleRate = wav.SampleRate;
                channels = wav.Channels;
                dataOffset = wav.DataOffset;
            }
            else
            {
                sampleRate = voice.DefaultSampleRate;
                channels = 1;
                dataOffset = 0;
            }

            if (dataOffset >= rawAudio.Length)
            {
                EmitCompleted(token, cancelled: false, error: null);
                return;
            }

            // 2. Потоково отправляем 16-битный PCM порциями ~20 мс с живой громкостью и паузой.
            StreamPcmToPlayer(player, rawAudio, dataOffset, sampleRate, channels, ct);
            ct.ThrowIfCancellationRequested();

            EmitCompleted(token, cancelled: false, error: null);
        }
        catch (OperationCanceledException)
        {
            EmitCompleted(token, cancelled: true, error: null);
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested)
            {
                EmitCompleted(token, cancelled: true, error: null);
            }
            else
            {
                _logger?.Error($"Ошибка озвучивания Linux TTS: {ex.Message}", ex);
                EmitCompleted(token, cancelled: false, error: ex);
            }
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_activeSpeakCts, cts))
                {
                    _activeSpeakCts = null;
                }
            }

            cts.Dispose();
        }
    }

    private byte[] SynthesizeAudio(LinuxVoiceEntry voice, string text, int rate, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = voice.ExecutablePath,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        switch (voice.Backend)
        {
            case LinuxTtsBackendKind.Piper:
                psi.ArgumentList.Add("--model");
                psi.ArgumentList.Add(voice.EngineVoiceArgument);
                psi.ArgumentList.Add("--length_scale");
                psi.ArgumentList.Add(LinuxTtsDiscovery.MapRateToPiperLengthScale(rate));
                psi.ArgumentList.Add("--output_raw");
                break;

            case LinuxTtsBackendKind.RhVoice:
                psi.ArgumentList.Add("-p");
                psi.ArgumentList.Add(voice.EngineVoiceArgument);
                psi.ArgumentList.Add("-r");
                psi.ArgumentList.Add(LinuxTtsDiscovery.MapRateToRhVoicePercent(rate).ToString());
                psi.ArgumentList.Add("-o");
                psi.ArgumentList.Add("-");
                break;

            case LinuxTtsBackendKind.EspeakNg:
                psi.ArgumentList.Add("-v");
                psi.ArgumentList.Add(voice.EngineVoiceArgument);
                psi.ArgumentList.Add("-s");
                psi.ArgumentList.Add(LinuxTtsDiscovery.MapRateToEspeakWpm(rate).ToString());
                psi.ArgumentList.Add("--stdout");
                break;
        }

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Не удалось запустить синтезатор «{voice.ExecutablePath}».");

        lock (_sync)
        {
            _activeSynthProcess = process;
        }

        try
        {
            using var reg = ct.Register(() => TryKillProcess(process));

            var outputMs = new MemoryStream(capacity: 65536);
            var stdoutTask = process.StandardOutput.BaseStream.CopyToAsync(outputMs, ct);
            var stderrTask = process.StandardError.ReadToEndAsync(ct);

            using (var writer = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)))
            {
                writer.WriteLine(text);
                writer.Flush();
            }

            stdoutTask.GetAwaiter().GetResult();
            process.WaitForExit();
            var stderr = stderrTask.GetAwaiter().GetResult();

            ct.ThrowIfCancellationRequested();

            if (process.ExitCode != 0 && outputMs.Length == 0)
            {
                throw new InvalidOperationException(
                    $"Синтезатор {voice.Descriptor.Name} завершился с кодом {process.ExitCode}: {stderr.Trim()}");
            }

            return outputMs.ToArray();
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_activeSynthProcess, process))
                {
                    _activeSynthProcess = null;
                }
            }
        }
    }

    private void StreamPcmToPlayer(
        LinuxAudioPlayerInfo player,
        byte[] rawAudio,
        int dataOffset,
        int sampleRate,
        int channels,
        CancellationToken ct)
    {
        var psi = CreatePlayerStartInfo(player, sampleRate, channels);
        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Не удалось запустить аудиоплеер «{player.ExecutablePath}».");

        lock (_sync)
        {
            _activePlayerProcess = process;
        }

        try
        {
            using var reg = ct.Register(() => TryKillProcess(process));

            var stderrTask = process.StandardError.ReadToEndAsync(ct);

            // Порция ~20 мс (выровнена по размеру сэмпла = 2 * channels байт) обеспечивает мгновенную реакцию громкости и паузы.
            var frameAlign = Math.Max(2, channels * 2);
            var chunkBytes = Math.Max(frameAlign * 64, (sampleRate * frameAlign) / 50);
            chunkBytes -= chunkBytes % frameAlign;

            var buffer = new byte[chunkBytes];
            var stdin = process.StandardInput.BaseStream;
            var offset = dataOffset;

            while (offset < rawAudio.Length)
            {
                ct.ThrowIfCancellationRequested();

                // Если включена пауза, ждём возобновления или отмены без потери текущей позиции в аудиопотоке.
                _notPausedGate.Wait(ct);
                ct.ThrowIfCancellationRequested();

                var remaining = rawAudio.Length - offset;
                var toCopy = Math.Min(chunkBytes, remaining);
                toCopy -= toCopy % frameAlign;
                if (toCopy <= 0)
                {
                    break;
                }

                Buffer.BlockCopy(rawAudio, offset, buffer, 0, toCopy);
                var scalar = Volatile.Read(ref _volume) / 100f;
                WavHeaderParser.ScalePcm16InPlace(buffer.AsSpan(0, toCopy), scalar);

                stdin.Write(buffer, 0, toCopy);
                stdin.Flush();

                offset += toCopy;
            }

            stdin.Close();
            process.WaitForExit();
            _ = stderrTask.GetAwaiter().GetResult();
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_activePlayerProcess, process))
                {
                    _activePlayerProcess = null;
                }
            }
        }
    }

    private static ProcessStartInfo CreatePlayerStartInfo(LinuxAudioPlayerInfo player, int sampleRate, int channels)
    {
        var psi = new ProcessStartInfo
        {
            FileName = player.ExecutablePath,
            RedirectStandardInput = true,
            RedirectStandardOutput = false,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        switch (player.Kind)
        {
            case "paplay":
                psi.ArgumentList.Add("--raw");
                psi.ArgumentList.Add($"--rate={sampleRate}");
                psi.ArgumentList.Add($"--channels={channels}");
                psi.ArgumentList.Add("--format=s16le");
                psi.ArgumentList.Add("--client-name=BookSpeaker");
                psi.ArgumentList.Add("--stream-name=BookSpeaker");
                // Небольшой буфер (~80 мс) гарантирует мгновенный отклик на изменение громкости и паузу.
                psi.ArgumentList.Add("--latency-msec=80");
                break;

            case "pw-play":
                psi.ArgumentList.Add("--raw");
                psi.ArgumentList.Add("--rate");
                psi.ArgumentList.Add(sampleRate.ToString());
                psi.ArgumentList.Add("--channels");
                psi.ArgumentList.Add(channels.ToString());
                psi.ArgumentList.Add("--format");
                psi.ArgumentList.Add("s16");
                psi.ArgumentList.Add("-");
                break;

            default:
                // aplay (ALSA)
                psi.ArgumentList.Add("-q");
                psi.ArgumentList.Add("-t");
                psi.ArgumentList.Add("raw");
                psi.ArgumentList.Add("-f");
                psi.ArgumentList.Add("S16_LE");
                psi.ArgumentList.Add("-r");
                psi.ArgumentList.Add(sampleRate.ToString());
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add(channels.ToString());
                psi.ArgumentList.Add("-");
                break;
        }

        return psi;
    }

    private void RefreshVoicesLocked()
    {
        var previousName = _selectedVoice?.Descriptor.Name;
        _voices = LinuxTtsDiscovery.DiscoverVoices().ToList();

        if (!string.IsNullOrWhiteSpace(previousName))
        {
            _selectedVoice = _voices.FirstOrDefault(v =>
                string.Equals(v.Descriptor.Name, previousName, StringComparison.OrdinalIgnoreCase));
        }

        _selectedVoice ??= _voices.FirstOrDefault(v =>
            v.Descriptor.CultureName.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
            ?? _voices.FirstOrDefault();
    }

    private void CancelActiveLocked()
    {
        if (_activeSpeakCts is not null)
        {
            try
            {
                _activeSpeakCts.Cancel();
            }
            catch
            {
                // Игнорируем.
            }
        }

        TryKillProcess(_activeSynthProcess);
        TryKillProcess(_activePlayerProcess);
    }

    private static void TryKillProcess(Process? process)
    {
        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Процесс уже завершён.
        }
    }

    private void EmitCompleted(SpeechPromptToken token, bool cancelled, Exception? error)
    {
        if (_disposed)
        {
            return;
        }

        SpeakCompleted?.Invoke(this, new SpeechCompletedEventArgs(token, cancelled, error));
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
            CancelActiveLocked();
            _notPausedGate.Set();
        }

        _notPausedGate.Dispose();
    }
}
