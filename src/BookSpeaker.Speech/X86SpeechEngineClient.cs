using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BookSpeaker.Core.Models;
using BookSpeaker.Core.Speech;
using BookSpeaker.Core.Storage;

namespace BookSpeaker.Speech;

/// <summary>
/// Клиент 32-разрядного процесса-посредника BookSpeaker.SpeechHost.x86.exe.
/// Позволяет 64-битному приложению использовать установленные x86 SAPI5-голоса
/// без модификации реестра и без переключения основного процесса в x86.
/// </summary>
public sealed class X86SpeechEngineClient : ISpeechEngine
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly object _writeLock = new();
    private readonly IDiagnosticLogger? _logger;
    private readonly Process _process;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<HostMessage>> _pendingRequests = new();
    private readonly TaskCompletionSource<HostMessage> _readyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private SpeechPromptToken? _inFlightToken;
    private string? _currentVoiceName;
    private int _rate;
    private int _volume = 100;
    private bool _disposed;

    public X86SpeechEngineClient(string hostExecutablePath, IDiagnosticLogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostExecutablePath);
        if (!File.Exists(hostExecutablePath))
        {
            throw new FileNotFoundException("Исполняемый файл x86-посредника SAPI5 не найден.", hostExecutablePath);
        }

        _logger = logger;
        HostExecutablePath = hostExecutablePath;

        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var startInfo = new ProcessStartInfo
        {
            FileName = hostExecutablePath,
            Arguments = $"--parent-pid {Environment.ProcessId}",
            WorkingDirectory = Path.GetDirectoryName(hostExecutablePath) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = utf8NoBom,
            StandardOutputEncoding = utf8NoBom,
            StandardErrorEncoding = utf8NoBom
        };

        _process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true
        };

        if (!_process.Start())
        {
            _process.Dispose();
            throw new InvalidOperationException("Не удалось запустить 32-разрядный процесс-посредник SAPI5.");
        }

        _ = Task.Run(ReadStdoutLoopAsync);
        _ = Task.Run(DrainStderrLoopAsync);

        if (!_readyTcs.Task.Wait(HandshakeTimeout))
        {
            Dispose();
            throw new TimeoutException("32-разрядный процесс-посредник SAPI5 не ответил вовремя при запуске.");
        }

        var readyMessage = _readyTcs.Task.GetAwaiter().GetResult();
        if (!string.Equals(readyMessage.Type, "ready", StringComparison.OrdinalIgnoreCase))
        {
            var err = readyMessage.Error ?? "Неизвестная ошибка запуска x86 SAPI5-посредника.";
            Dispose();
            throw new InvalidOperationException(err);
        }

        _logger?.Info($"Запущен 32-разрядный посредник SAPI5 (PID={_process.Id}, is64Bit={readyMessage.Is64Bit}).");
    }

    public string HostExecutablePath { get; }

    public event EventHandler<SpeechCompletedEventArgs>? SpeakCompleted;

    public string? CurrentVoiceName => _currentVoiceName;

    public int Rate
    {
        get => _rate;
        set
        {
            _rate = Math.Clamp(value, -10, 10);
            if (!_disposed)
            {
                SendCommandSafe(new { cmd = "set_rate", rate = _rate });
            }
        }
    }

    public int Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0, 100);
            if (!_disposed)
            {
                SendCommandSafe(new { cmd = "set_volume", volume = _volume });
            }
        }
    }

    public IReadOnlyList<VoiceDescriptor> GetInstalledVoices()
    {
        ThrowIfDisposed();

        var response = SendRequestSync(new { cmd = "list_voices" });
        if (response.Ok == false)
        {
            throw new InvalidOperationException(response.Error ?? "Не удалось получить список 32-разрядных голосов SAPI5.");
        }

        if (response.Voices is null || response.Voices.Count == 0)
        {
            return Array.Empty<VoiceDescriptor>();
        }

        return response.Voices
            .Where(v => v.Enabled && !string.IsNullOrWhiteSpace(v.Name))
            .Select(v => new VoiceDescriptor(
                Id: string.IsNullOrWhiteSpace(v.Id) ? v.Name : v.Id,
                Name: v.Name,
                CultureName: v.CultureName ?? string.Empty,
                Gender: v.Gender ?? string.Empty,
                Age: v.Age ?? string.Empty,
                Description: v.Description ?? string.Empty,
                Enabled: v.Enabled,
                Architecture: "x86"))
            .ToList();
    }

    public void SelectVoice(string voiceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceName);
        ThrowIfDisposed();

        var response = SendRequestSync(new { cmd = "select_voice", voiceName });
        if (response.Ok != true)
        {
            throw new InvalidOperationException(response.Error ?? $"Не удалось выбрать 32-разрядный голос «{voiceName}».");
        }

        _currentVoiceName = voiceName;
    }

    public SpeechPromptToken SpeakAsync(string text, long sessionId, int blockIndex, int chunkIndex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ThrowIfDisposed();

        var token = new SpeechPromptToken(Guid.NewGuid(), sessionId, blockIndex, chunkIndex);
        Volatile.Write(ref _inFlightToken, token);

        SendCommand(new
        {
            cmd = "speak",
            tokenId = token.TokenId.ToString("D"),
            sessionId,
            blockIndex,
            chunkIndex,
            text
        });

        return token;
    }

    public void SpeakAsyncCancelAll()
    {
        if (_disposed)
        {
            return;
        }

        Volatile.Write(ref _inFlightToken, null);
        SendCommandSafe(new { cmd = "cancel" });
    }

    public void Pause()
    {
        if (_disposed)
        {
            return;
        }

        SendCommandSafe(new { cmd = "pause" });
    }

    public void Resume()
    {
        if (_disposed)
        {
            return;
        }

        SendCommandSafe(new { cmd = "resume" });
    }

    private HostMessage SendRequestSync(object payload)
    {
        var reqId = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<HostMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingRequests[reqId] = tcs;

        try
        {
            // Добавляем reqId в объект команды через словарь сериализации.
            var element = JsonSerializer.SerializeToElement(payload, JsonOptions);
            var dict = new Dictionary<string, object?> { ["reqId"] = reqId };
            foreach (var prop in element.EnumerateObject())
            {
                dict[prop.Name] = prop.Value;
            }

            SendCommand(dict);

            if (!tcs.Task.Wait(RequestTimeout))
            {
                throw new TimeoutException("32-разрядный процесс-посредник SAPI5 не ответил на запрос в отведённое время.");
            }

            return tcs.Task.GetAwaiter().GetResult();
        }
        finally
        {
            _pendingRequests.TryRemove(reqId, out _);
        }
    }

    private void SendCommand(object payload)
    {
        var json = JsonSerializer.Serialize(payload, JsonOptions);
        lock (_writeLock)
        {
            ThrowIfDisposed();
            if (_process.HasExited)
            {
                throw new InvalidOperationException("32-разрядный процесс-посредник SAPI5 неожиданно завершился.");
            }

            _process.StandardInput.WriteLine(json);
            _process.StandardInput.Flush();
        }
    }

    private void SendCommandSafe(object payload)
    {
        try
        {
            SendCommand(payload);
        }
        catch (Exception ex)
        {
            _logger?.Warning($"Не удалось отправить команду в x86-посредник SAPI5: {ex.Message}");
        }
    }

    private async Task ReadStdoutLoopAsync()
    {
        try
        {
            while (!_disposed)
            {
                var line = await _process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                HostMessage? msg;
                try
                {
                    msg = JsonSerializer.Deserialize<HostMessage>(line, JsonOptions);
                }
                catch (JsonException)
                {
                    continue;
                }

                if (msg is null || string.IsNullOrWhiteSpace(msg.Type))
                {
                    continue;
                }

                switch (msg.Type.ToLowerInvariant())
                {
                    case "ready":
                    case "init_error":
                        _readyTcs.TrySetResult(msg);
                        break;

                    case "voices":
                    case "ack":
                        if (!string.IsNullOrWhiteSpace(msg.ReqId)
                            && _pendingRequests.TryRemove(msg.ReqId, out var tcs))
                        {
                            tcs.TrySetResult(msg);
                        }
                        break;

                    case "speak_completed":
                        HandleSpeakCompletedMessage(msg);
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            _logger?.Warning($"Канал чтения x86-посредника SAPI5 прерван: {ex.Message}");
        }
        finally
        {
            HandleHostDisconnected();
        }
    }

    private async Task DrainStderrLoopAsync()
    {
        try
        {
            while (!_disposed)
            {
                var line = await _process.StandardError.ReadLineAsync().ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (!string.IsNullOrWhiteSpace(line))
                {
                    _logger?.Warning($"[x86-host stderr] {line}");
                }
            }
        }
        catch
        {
            // Игнорируем закрытие stderr.
        }
    }

    private void HandleSpeakCompletedMessage(HostMessage msg)
    {
        var tokenId = Guid.TryParse(msg.TokenId, out var parsed) ? parsed : Guid.Empty;
        var token = new SpeechPromptToken(
            tokenId,
            msg.SessionId ?? 0,
            msg.BlockIndex ?? 0,
            msg.ChunkIndex ?? 0);

        var current = Volatile.Read(ref _inFlightToken);
        if (current is not null && current.TokenId == token.TokenId)
        {
            Interlocked.CompareExchange(ref _inFlightToken, null, current);
        }

        Exception? error = string.IsNullOrWhiteSpace(msg.Error)
            ? null
            : new InvalidOperationException(msg.Error);

        SpeakCompleted?.Invoke(this, new SpeechCompletedEventArgs(token, msg.Cancelled == true, error));
    }

    private void HandleHostDisconnected()
    {
        var disconnectError = new InvalidOperationException("32-разрядный процесс-посредник SAPI5 неожиданно завершил работу.");
        _readyTcs.TrySetResult(new HostMessage { Type = "init_error", Error = disconnectError.Message });

        foreach (var pair in _pendingRequests)
        {
            if (_pendingRequests.TryRemove(pair.Key, out var tcs))
            {
                tcs.TrySetException(disconnectError);
            }
        }

        if (!_disposed)
        {
            var inFlight = Interlocked.Exchange(ref _inFlightToken, null);
            if (inFlight is not null)
            {
                SpeakCompleted?.Invoke(this, new SpeechCompletedEventArgs(inFlight, cancelled: false, error: disconnectError));
            }
        }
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
        Volatile.Write(ref _inFlightToken, null);

        try
        {
            lock (_writeLock)
            {
                if (!_process.HasExited)
                {
                    var shutdownJson = JsonSerializer.Serialize(new { cmd = "shutdown" }, JsonOptions);
                    _process.StandardInput.WriteLine(shutdownJson);
                    _process.StandardInput.Flush();
                    _process.StandardInput.Close();
                }
            }

            if (!_process.HasExited && !_process.WaitForExit(1500))
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ошибки при остановке дочернего процесса не должны прерывать выход.
        }
        finally
        {
            _process.Dispose();
        }
    }

    private sealed class VoiceDto
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string? CultureName { get; set; }
        public string? Gender { get; set; }
        public string? Age { get; set; }
        public string? Description { get; set; }
        public bool Enabled { get; set; }
    }

    private sealed class HostMessage
    {
        public string Type { get; set; } = string.Empty;
        public string? ReqId { get; set; }
        public bool? Ok { get; set; }
        public bool? Is64Bit { get; set; }
        public string? Error { get; set; }
        public string? TokenId { get; set; }
        public long? SessionId { get; set; }
        public int? BlockIndex { get; set; }
        public int? ChunkIndex { get; set; }
        public bool? Cancelled { get; set; }
        public List<VoiceDto>? Voices { get; set; }
    }
}
