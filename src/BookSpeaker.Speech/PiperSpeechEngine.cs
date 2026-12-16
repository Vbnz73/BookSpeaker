using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BookSpeaker.Core.Models;
using BookSpeaker.Core.Speech;
using BookSpeaker.Core.Storage;
using NAudio.Wave;

namespace BookSpeaker.Speech;

public sealed record PiperSpeechEngineOptions(
    string PythonExecutablePath,
    string WorkerScriptPath,
    string VoicesJsonPath,
    string VoicesDirectory,
    string EspeakDataDirectory,
    string SileroAssetsDirectory,
    string UserDictionaryPath);

internal sealed record PiperSynthesisResult(byte[] WavBytes, int SampleRate, string PreparedText);

/// <summary>
/// Persistent JSON-lines bridge to the Python Piper worker. A cancelled request kills the
/// worker process so that synthesis cannot continue in the background.
/// </summary>
internal sealed class PiperWorkerClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    // Первый запуск загружает ONNX-модель; обычный ответ синтеза ограничен двумя минутами.
    private static readonly TimeSpan WorkerStartupTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan SynthesisResponseTimeout = TimeSpan.FromMinutes(2);

    private readonly PiperSpeechEngineOptions _options;
    private readonly IDiagnosticLogger? _logger;
    private readonly SemaphoreSlim _requestLock = new(1, 1);
    private readonly object _processSync = new();

    private Process? _process;
    private StreamWriter? _stdin;
    private StreamReader? _stdout;
    private bool _disposed;

    public PiperWorkerClient(PiperSpeechEngineOptions options, IDiagnosticLogger? logger)
    {
        _options = options;
        _logger = logger;
    }

    public async Task<PiperSynthesisResult> SynthesizeAsync(
        string voiceId,
        string text,
        int rate,
        CancellationToken cancellationToken)
    {
        await _requestLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        var timeoutStage = "запуска";
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            using (var startupTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                startupTimeout.CancelAfter(WorkerStartupTimeout);
                await EnsureStartedAsync(startupTimeout.Token).ConfigureAwait(false);
            }

            timeoutStage = "ожидания результата синтеза";
            using var responseTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            responseTimeout.CancelAfter(SynthesisResponseTimeout);

            var requestId = Guid.NewGuid().ToString("N");
            var request = JsonSerializer.Serialize(new
            {
                id = requestId,
                voice = voiceId,
                text,
                rate
            });

            await _stdin!.WriteLineAsync(request.AsMemory(), responseTimeout.Token).ConfigureAwait(false);
            await _stdin.FlushAsync(responseTimeout.Token).ConfigureAwait(false);

            while (true)
            {
                var line = await _stdout!.ReadLineAsync(responseTimeout.Token).ConfigureAwait(false);
                if (line is null)
                    throw new InvalidOperationException("Piper worker завершился до получения результата.");

                var message = JsonSerializer.Deserialize<WorkerMessage>(line, JsonOptions);
                if (message is null)
                    continue;

                if (string.Equals(message.Type, "warning", StringComparison.OrdinalIgnoreCase))
                {
                    _logger?.Warning($"Piper worker: {message.Message}");
                    continue;
                }

                if (string.Equals(message.Type, "fatal", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(message.Message ?? "Критическая ошибка Piper worker.");

                if (!string.Equals(message.Type, "result", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(message.Id, requestId, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!message.Ok)
                    throw new InvalidOperationException(message.Error ?? "Piper не смог синтезировать текст.");

                if (string.IsNullOrWhiteSpace(message.WavBase64))
                    throw new InvalidDataException("Piper worker вернул пустой аудиоблок.");

                return new PiperSynthesisResult(
                    Convert.FromBase64String(message.WavBase64),
                    message.SampleRate,
                    message.PreparedText ?? text);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            StopWorker();
            throw new TimeoutException($"Piper worker не ответил в отведённое время во время {timeoutStage}.");
        }
        catch (OperationCanceledException)
        {
            StopWorker();
            throw;
        }
        catch
        {
            StopWorker();
            throw;
        }
        finally
        {
            _requestLock.Release();
        }
    }

    private async Task EnsureStartedAsync(CancellationToken cancellationToken)
    {
        lock (_processSync)
        {
            if (_process is { HasExited: false })
                return;

            StopWorkerLocked();

            if (!File.Exists(_options.PythonExecutablePath))
                throw new FileNotFoundException("Не найден встроенный Python для Piper.", _options.PythonExecutablePath);
            if (!File.Exists(_options.WorkerScriptPath))
                throw new FileNotFoundException("Не найден скрипт Piper worker.", _options.WorkerScriptPath);

            var startInfo = new ProcessStartInfo
            {
                FileName = _options.PythonExecutablePath,
                WorkingDirectory = Path.GetDirectoryName(_options.WorkerScriptPath)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false)
            };

            startInfo.Environment["PYTHONUTF8"] = "1";
            startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
            startInfo.ArgumentList.Add("-u");
            startInfo.ArgumentList.Add(_options.WorkerScriptPath);
            startInfo.ArgumentList.Add("--voices-json");
            startInfo.ArgumentList.Add(_options.VoicesJsonPath);
            startInfo.ArgumentList.Add("--voices-dir");
            startInfo.ArgumentList.Add(_options.VoicesDirectory);
            startInfo.ArgumentList.Add("--espeak-data-dir");
            startInfo.ArgumentList.Add(_options.EspeakDataDirectory);
            startInfo.ArgumentList.Add("--silero-assets-dir");
            startInfo.ArgumentList.Add(_options.SileroAssetsDirectory);
            startInfo.ArgumentList.Add("--user-dictionary");
            startInfo.ArgumentList.Add(_options.UserDictionaryPath);

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.ErrorDataReceived += (_, args) =>
            {
                if (!string.IsNullOrWhiteSpace(args.Data))
                    _logger?.Info($"Piper: {args.Data}");
            };

            if (!process.Start())
                throw new InvalidOperationException("Не удалось запустить Piper worker.");

            process.BeginErrorReadLine();
            _process = process;
            _stdin = process.StandardInput;
            _stdout = process.StandardOutput;
        }

        var readyLine = await _stdout!.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        if (readyLine is null)
            throw new InvalidOperationException("Piper worker не прислал сигнал готовности.");

        var ready = JsonSerializer.Deserialize<WorkerMessage>(readyLine, JsonOptions);
        if (!string.Equals(ready?.Type, "ready", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(ready?.Message ?? "Piper worker не готов к работе.");

        _logger?.Info("Piper worker запущен; Silero Homosolver готов.");
    }

    private void StopWorker()
    {
        lock (_processSync)
            StopWorkerLocked();
    }

    private void StopWorkerLocked()
    {
        var process = _process;
        _process = null;
        _stdin = null;
        _stdout = null;

        if (process is null)
            return;

        try
        {
            if (process.HasExited)
            {
                var exitCode = process.ExitCode;
                if (exitCode != 0)
                    _logger?.Warning($"Piper worker завершился с кодом {exitCode}.");
            }
            else
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(1500);
            }
        }
        catch
        {
            // Процесс мог завершиться между проверкой состояния и чтением ExitCode.
        }
        finally
        {
            process.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        StopWorker();
    }

    private sealed class WorkerMessage
    {
        [JsonPropertyName("type")] public string? Type { get; set; }
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("ok")] public bool Ok { get; set; }
        [JsonPropertyName("error")] public string? Error { get; set; }
        [JsonPropertyName("message")] public string? Message { get; set; }
        [JsonPropertyName("sample_rate")] public int SampleRate { get; set; }
        [JsonPropertyName("wav_base64")] public string? WavBase64 { get; set; }
        [JsonPropertyName("prepared_text")] public string? PreparedText { get; set; }
    }
}

/// <summary>
/// Piper TTS engine. Text preparation and synthesis run in one persistent Python worker;
/// NAudio handles playback, pause, cancellation and live volume on the Windows side.
/// </summary>
public sealed class PiperSpeechEngine : ISpeechEngine
{
    private readonly object _sync = new();
    private readonly PiperWorkerClient _worker;
    private readonly IReadOnlyList<PiperVoiceDefinition> _voiceDefinitions;
    private readonly Dictionary<string, PiperVoiceDefinition> _voicesById;
    private readonly IDiagnosticLogger? _logger;

    private WaveOutEvent? _output;
    private CancellationTokenSource? _activeCancellation;
    private SpeechPromptToken? _activePrompt;
    private string? _currentVoiceId;
    private string? _currentVoiceName;
    private int _rate;
    private int _volume = 100;
    private bool _isPaused;
    private bool _disposed;

    public static PiperSpeechEngine? TryCreateDefault(
        AppPaths paths,
        IDiagnosticLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var appDirectory = AppContext.BaseDirectory;
        var distributionDirectory = Directory.GetParent(
            Path.TrimEndingDirectorySeparator(appDirectory))?.FullName;
        var bundledRuntimeDirectories = new List<string>
        {
            Path.Combine(appDirectory, "piper-runtime")
        };
        if (distributionDirectory is not null)
            bundledRuntimeDirectories.Add(Path.Combine(distributionDirectory, "piper-runtime"));

        var pythonPath = Environment.GetEnvironmentVariable("BOOKSPEAKER_PYTHON");
        if (string.IsNullOrWhiteSpace(pythonPath))
        {
            pythonPath = new[] { paths.PiperPythonExecutablePath }
                .Concat(bundledRuntimeDirectories.Select(directory => Path.Combine(directory, "python.exe")))
                .FirstOrDefault(File.Exists)
                ?? paths.PiperPythonExecutablePath;
        }

        var workerPath = Path.Combine(appDirectory, "Runtime", "Python", "piper_worker.py");
        var appAssets = Path.Combine(appDirectory, "Assets");
        var voicesDirectory = new[] { paths.PiperVoicesDirectory }
            .Concat(new[]
            {
                Path.Combine(appDirectory, "piper-voices"),
                distributionDirectory is null ? string.Empty : Path.Combine(distributionDirectory, "piper-voices"),
                Path.Combine(appAssets, "PiperVoices")
            })
            .FirstOrDefault(directory => File.Exists(Path.Combine(directory, "voices.json")))
            ?? paths.PiperVoicesDirectory;
        var voicesJson = Path.Combine(voicesDirectory, "voices.json");
        var espeakDirectory = new[]
            {
                paths.PiperEspeakDataDirectory,
                Path.Combine(appAssets, "espeak-ng-data")
            }
            .FirstOrDefault(directory => File.Exists(Path.Combine(directory, "phondata")))
            ?? paths.PiperEspeakDataDirectory;
        var sileroDirectory = new[]
            {
                paths.PiperSileroAssetsDirectory,
                Path.Combine(appAssets, "Silero")
            }
            .FirstOrDefault(directory => File.Exists(Path.Combine(directory, "homosolver.fp16.onnx")))
            ?? paths.PiperSileroAssetsDirectory;
        if (!File.Exists(pythonPath)
            || !File.Exists(workerPath)
            || !File.Exists(voicesJson)
            || !Directory.Exists(espeakDirectory)
            || !File.Exists(Path.Combine(sileroDirectory, "homosolver.fp16.onnx")))
        {
            logger?.Info("Piper runtime is not installed; SAPI5 voices remain available.");
            return null;
        }

        return new PiperSpeechEngine(
            new PiperSpeechEngineOptions(
                pythonPath,
                workerPath,
                voicesJson,
                voicesDirectory,
                espeakDirectory,
                sileroDirectory,
                paths.PiperUserDictionaryFilePath),
            logger);
    }

    public PiperSpeechEngine(PiperSpeechEngineOptions options, IDiagnosticLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _logger = logger;

        if (!File.Exists(options.VoicesJsonPath))
            throw new FileNotFoundException("Не найден список голосов Piper.", options.VoicesJsonPath);

        _voiceDefinitions = JsonSerializer.Deserialize<List<PiperVoiceDefinition>>(
            File.ReadAllText(options.VoicesJsonPath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? new List<PiperVoiceDefinition>();

        _voiceDefinitions = _voiceDefinitions
            .Where(voice =>
                !string.IsNullOrWhiteSpace(voice.Id)
                && File.Exists(Path.Combine(options.VoicesDirectory, voice.Model))
                && File.Exists(Path.Combine(options.VoicesDirectory, voice.Config)))
            .ToArray();

        if (_voiceDefinitions.Count == 0)
            throw new InvalidOperationException("Не найдены модели голосов Piper Mari и Дедок.");

        _voicesById = _voiceDefinitions.ToDictionary(
            voice => voice.Id,
            StringComparer.OrdinalIgnoreCase);
        _worker = new PiperWorkerClient(options, logger);

        var defaultVoice = _voiceDefinitions.FirstOrDefault(voice =>
            voice.Id.Contains("mari", StringComparison.OrdinalIgnoreCase))
            ?? _voiceDefinitions[0];
        _currentVoiceId = defaultVoice.Id;
        _currentVoiceName = defaultVoice.Name;
    }

    public event EventHandler<SpeechCompletedEventArgs>? SpeakCompleted;

    public string? CurrentVoiceName
    {
        get
        {
            lock (_sync)
                return _currentVoiceName;
        }
    }

    public int Rate
    {
        get { lock (_sync) return _rate; }
        set { lock (_sync) _rate = Math.Clamp(value, -10, 10); }
    }

    public int Volume
    {
        get { lock (_sync) return _volume; }
        set
        {
            lock (_sync)
            {
                _volume = Math.Clamp(value, 0, 100);
                if (_output is not null)
                    _output.Volume = _volume / 100f;
            }
        }
    }

    public IReadOnlyList<VoiceDescriptor> GetInstalledVoices()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _voiceDefinitions.Select(voice => new VoiceDescriptor(
                Id: voice.Id,
                Name: voice.Name,
                CultureName: voice.Culture,
                Gender: voice.Gender,
                Age: "Adult",
                Description: voice.Description,
                Enabled: true,
                Architecture: "x64",
                Engine: "Piper")).ToArray();
        }
    }

    public void SelectVoice(string voiceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceId);
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var voice = _voicesById.TryGetValue(voiceId, out var byId)
                ? byId
                : _voiceDefinitions.FirstOrDefault(item =>
                    string.Equals(item.Name, voiceId, StringComparison.OrdinalIgnoreCase));

            if (voice is null)
                throw new ArgumentException($"Голос Piper «{voiceId}» не найден.", nameof(voiceId));

            _currentVoiceId = voice.Id;
            _currentVoiceName = voice.Name;
        }
    }

    public SpeechPromptToken SpeakAsync(string text, long sessionId, int blockIndex, int chunkIndex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        SpeechPromptToken prompt;
        CancellationTokenSource cancellation;
        string voiceId;
        int rate;

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_currentVoiceId is null)
                throw new InvalidOperationException("Не выбран голос Piper.");

            CancelActiveLocked();
            prompt = new SpeechPromptToken(Guid.NewGuid(), sessionId, blockIndex, chunkIndex);
            cancellation = new CancellationTokenSource();
            _activeCancellation = cancellation;
            _activePrompt = prompt;
            voiceId = _currentVoiceId;
            rate = _rate;
        }

        _ = RunSpeakAsync(text, voiceId, rate, prompt, cancellation);
        return prompt;
    }

    private async Task RunSpeakAsync(
        string text,
        string voiceId,
        int rate,
        SpeechPromptToken prompt,
        CancellationTokenSource cancellation)
    {
        var cancelled = false;
        Exception? error = null;

        try
        {
            var result = await _worker.SynthesizeAsync(
                voiceId, text, rate, cancellation.Token).ConfigureAwait(false);
            await PlayWavAsync(result.WavBytes, cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            error = ex;
            _logger?.Error($"Ошибка Piper при озвучивании блока {prompt.BlockIndex}: {ex.Message}", ex);
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_activePrompt, prompt))
                {
                    _activePrompt = null;
                    _activeCancellation = null;
                }
            }

            cancellation.Dispose();
            SpeakCompleted?.Invoke(this, new SpeechCompletedEventArgs(prompt, cancelled, error));
        }
    }

    private async Task PlayWavAsync(byte[] wavBytes, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(wavBytes, writable: false);
        using var reader = new WaveFileReader(stream);
        using var output = new WaveOutEvent();

        output.Volume = Volume / 100f;
        var stopped = new TaskCompletionSource<StoppedEventArgs>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        output.PlaybackStopped += (_, args) => stopped.TrySetResult(args);
        output.Init(reader);

        try
        {
            lock (_sync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _output = output;
                output.Play();
                if (_isPaused)
                    output.Pause();
            }

            using var registration = cancellationToken.Register(() =>
            {
                try { output.Stop(); } catch { }
            });

            var result = await stopped.Task.ConfigureAwait(false);
            if (result.Exception is not null)
                throw result.Exception;
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_output, output))
                    _output = null;
            }
        }
    }

    public void SpeakAsyncCancelAll()
    {
        CancellationTokenSource? cancellation;
        WaveOutEvent? output;
        lock (_sync)
        {
            if (_disposed)
                return;

            cancellation = _activeCancellation;
            output = _output;
            _isPaused = false;
        }

        cancellation?.Cancel();
        try { output?.Stop(); } catch { }
    }

    private void CancelActiveLocked()
    {
        _activeCancellation?.Cancel();
        try { _output?.Stop(); } catch { }
        _isPaused = false;
    }

    public void Pause()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _isPaused = true;
            _output?.Pause();
        }
    }

    public void Resume()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _isPaused = false;
            _output?.Play();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            _disposed = true;
            _activeCancellation?.Cancel();
            try { _output?.Stop(); } catch { }
            _output = null;
        }

        _worker.Dispose();
    }

    private sealed class PiperVoiceDefinition
    {
        [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
        [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
        [JsonPropertyName("model")] public string Model { get; set; } = string.Empty;
        [JsonPropertyName("config")] public string Config { get; set; } = string.Empty;
        [JsonPropertyName("culture")] public string Culture { get; set; } = "ru-RU";
        [JsonPropertyName("gender")] public string Gender { get; set; } = string.Empty;
        [JsonPropertyName("description")] public string Description { get; set; } = string.Empty;
    }
}
