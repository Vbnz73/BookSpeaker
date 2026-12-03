using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace BookSpeaker.SpeechHost.x86;

/// <summary>
/// Выделенный 32-разрядный (x86) процесс-посредник COM SAPI5 (SAPI.SpVoice).
/// Позволяет 64-разрядному BookSpeaker использовать 32-разрядные SAPI5-голоса
/// (включая старые сборки RHVoice, IVONA, Acapela и др.) без изменения реестра Windows.
/// </summary>
internal static class Program
{
    private const int SvsfAsync = 1;
    private const int SvsfPurgeBeforeSpeak = 2;
    private const int SvsfIsNotXml = 16;
    private const int PollIntervalMs = 60;
    private const long MinPollDelayAfterSpeakMs = 100;
    private const int MaxSileroSentenceLength = 400;

    private static readonly char[] LineSeparators = ['\r', '\n'];
    private static readonly char[] TerminalPunctuation = ['.', '!', '?', '…'];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly object StdoutLock = new();
    private static readonly ConcurrentQueue<Action> StaQueue = new();
    private static readonly AutoResetEvent StaSignal = new(false);
    private static readonly ManualResetEventSlim InitReady = new(false);

    // Поля ниже используются только на выделенном STA-потоке.
    private static dynamic? _voice;
    private static readonly Dictionary<string, object> TokensByName = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, object> TokensById = new(StringComparer.OrdinalIgnoreCase);
    private static PromptCorrelation? _activeCorrelation;
    private static long _activeSpeakStartedTick;
    private static bool _isPaused;
    private static bool _pendingActiveSessionVolumeSync;
    private static int _rate;
    private static int _volume = 100;

    private static Exception? _initError;
    private static volatile bool _stopRequested;
    private static long _cancelEpoch;
    private static int _volumeUpdatePending;

    private static int Main(string[] args)
    {
        Console.InputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        StartParentWatchdogIfRequested(args);

        var staThread = new Thread(StaLoop)
        {
            Name = "BookSpeaker-x86-SAPI5-STA",
            IsBackground = true
        };
        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();

        if (!InitReady.Wait(TimeSpan.FromSeconds(15)))
        {
            WriteMessage(new HostMessage
            {
                Type = "init_error",
                Is64Bit = Environment.Is64BitProcess,
                Error = "Таймаут инициализации x86 COM SAPI.SpVoice."
            });
            ShutdownSta(staThread);
            return 1;
        }

        if (_initError is not null)
        {
            WriteMessage(new HostMessage
            {
                Type = "init_error",
                Is64Bit = Environment.Is64BitProcess,
                Error = $"Ошибка инициализации x86 COM SAPI.SpVoice: {_initError.Message}"
            });
            ShutdownSta(staThread);
            return 1;
        }

        WriteMessage(new HostMessage
        {
            Type = "ready",
            Is64Bit = Environment.Is64BitProcess
        });

        try
        {
            string? line;
            while ((line = Console.In.ReadLine()) is not null)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                HostCommand? command;
                try
                {
                    command = JsonSerializer.Deserialize<HostCommand>(line, JsonOptions);
                }
                catch (JsonException)
                {
                    continue;
                }

                if (command is null || string.IsNullOrWhiteSpace(command.Cmd))
                {
                    continue;
                }

                if (string.Equals(command.Cmd, "shutdown", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                DispatchCommand(command);
            }
        }
        catch
        {
            // При обрыве канала stdin корректно завершаем процесс.
        }
        finally
        {
            ShutdownSta(staThread);
        }

        return 0;
    }

    private static void DispatchCommand(HostCommand command)
    {
        switch (command.Cmd.ToLowerInvariant())
        {
            case "list_voices":
                PostToSta(() => HandleListVoicesOnSta(command.ReqId));
                break;

            case "select_voice":
                PostToSta(() => HandleSelectVoiceOnSta(command.ReqId, command.VoiceName));
                break;

            case "set_rate":
                var rate = Math.Clamp(command.Rate ?? 0, -10, 10);
                PostToSta(() =>
                {
                    _rate = rate;
                    if (_voice is not null)
                    {
                        try { _voice.Rate = rate; } catch { /* игнорируем */ }
                    }
                });
                break;

            case "set_volume":
                var volume = Math.Clamp(command.Volume ?? 100, 0, 100);
                Volatile.Write(ref _volume, volume);
                if (Interlocked.Exchange(ref _volumeUpdatePending, 1) == 0)
                {
                    PostToSta(ApplyVolumeOnSta);
                }
                break;

            case "speak":
                var capturedEpoch = Volatile.Read(ref _cancelEpoch);
                PostToSta(() => HandleSpeakOnSta(command, capturedEpoch));
                break;

            case "cancel":
                Interlocked.Increment(ref _cancelEpoch);
                PostToSta(() => PurgeSpeechOnSta(emitCancelled: true));
                break;

            case "pause":
                PostToSta(() =>
                {
                    if (_voice is null || _activeCorrelation is null || _isPaused)
                    {
                        return;
                    }

                    try
                    {
                        _voice.Pause();
                        _isPaused = true;
                    }
                    catch
                    {
                        // Игнорируем ошибку паузы.
                    }
                });
                break;

            case "resume":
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
                    catch
                    {
                        // Игнорируем ошибку возобновления.
                    }
                });
                break;
        }
    }

    private static void StaLoop()
    {
        try
        {
            var comType = Type.GetTypeFromProgID("SAPI.SpVoice", throwOnError: true)
                ?? throw new InvalidOperationException("COM-класс SAPI.SpVoice не зарегистрирован (x86).");
            _voice = Activator.CreateInstance(comType)
                ?? throw new InvalidOperationException("Не удалось создать экземпляр x86 SAPI.SpVoice.");
            _voice.Rate = _rate;
            ApplyVolumeOnSta();
        }
        catch (Exception ex)
        {
            _initError = ex;
            InitReady.Set();
            return;
        }

        InitReady.Set();

        try
        {
            while (!_stopRequested)
            {
                while (StaQueue.TryDequeue(out var action))
                {
                    if (_stopRequested)
                    {
                        break;
                    }

                    try
                    {
                        action();
                    }
                    catch
                    {
                        // Не роняем STA-цикл при одиночной ошибке.
                    }
                }

                if (_stopRequested)
                {
                    break;
                }

                PollCompletionOnSta();
                StaSignal.WaitOne(PollIntervalMs);
            }
        }
        finally
        {
            CleanupComOnSta();
        }
    }

    private static void PollCompletionOnSta()
    {
        if (_voice is null || _activeCorrelation is null || _isPaused)
        {
            return;
        }

        if (Environment.TickCount64 - _activeSpeakStartedTick < MinPollDelayAfterSpeakMs)
        {
            return;
        }

        if (_pendingActiveSessionVolumeSync)
        {
            if (HostAudioVolume.TrySetCurrentProcessVolume(Volatile.Read(ref _volume), out var updatedActive) && updatedActive)
            {
                _pendingActiveSessionVolumeSync = false;
            }
        }

        bool done;
        try
        {
            done = (bool)_voice.WaitUntilDone(0);
        }
        catch (Exception ex)
        {
            var failed = _activeCorrelation;
            _activeCorrelation = null;
            EmitSpeakCompleted(failed, cancelled: false, error: ex.Message);
            return;
        }

        if (done)
        {
            var completed = _activeCorrelation;
            _activeCorrelation = null;
            EmitSpeakCompleted(completed, cancelled: false, error: null);
        }
    }

    private static void HandleListVoicesOnSta(string? reqId)
    {
        try
        {
            var voices = EnumerateVoicesOnSta();
            WriteMessage(new HostMessage
            {
                Type = "voices",
                ReqId = reqId,
                Ok = true,
                Voices = voices
            });
        }
        catch (Exception ex)
        {
            WriteMessage(new HostMessage
            {
                Type = "voices",
                ReqId = reqId,
                Ok = false,
                Error = ex.Message,
                Voices = new List<VoiceDto>()
            });
        }
    }

    private static List<VoiceDto> EnumerateVoicesOnSta()
    {
        var voices = new List<VoiceDto>();
        TokensByName.Clear();
        TokensById.Clear();

        if (_voice is null)
        {
            return voices;
        }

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

                var rawLanguage = TryGetAttribute(token, "Language");
                var cultureName = ParseSapiLanguageToCulture(rawLanguage);
                var gender = TryGetAttribute(token, "Gender");
                var age = TryGetAttribute(token, "Age");
                var vendor = TryGetAttribute(token, "Vendor");

                TokensByName[name] = token;
                if (!string.IsNullOrWhiteSpace(id))
                {
                    TokensById[id] = token;
                }

                voices.Add(new VoiceDto
                {
                    Id = string.IsNullOrWhiteSpace(id) ? name : id,
                    Name = name,
                    CultureName = cultureName,
                    Gender = gender,
                    Age = age,
                    Description = !string.IsNullOrWhiteSpace(vendor) ? vendor : name,
                    Enabled = true
                });
            }
            catch
            {
                // Пропускаем отдельный повреждённый голос.
            }
        }

        return voices;
    }

    private static void HandleSelectVoiceOnSta(string? reqId, string? voiceName)
    {
        if (string.IsNullOrWhiteSpace(voiceName))
        {
            WriteMessage(new HostMessage
            {
                Type = "ack",
                ReqId = reqId,
                Ok = false,
                Error = "Имя голоса не указано."
            });
            return;
        }

        try
        {
            if (_voice is null)
            {
                throw new InvalidOperationException("Синтезатор x86 COM SAPI.SpVoice не инициализирован.");
            }

            if (TokensByName.Count == 0)
            {
                _ = EnumerateVoicesOnSta();
            }

            if (!TokensByName.TryGetValue(voiceName, out var token)
                && !TokensById.TryGetValue(voiceName, out token))
            {
                _ = EnumerateVoicesOnSta();
                if (!TokensByName.TryGetValue(voiceName, out token)
                    && !TokensById.TryGetValue(voiceName, out token))
                {
                    throw new ArgumentException($"Голос x86 SAPI5 «{voiceName}» не найден.");
                }
            }

            PurgeSpeechOnSta(emitCancelled: false);
            _voice.Voice = token;
            _voice.Rate = _rate;
            ApplyVolumeOnSta();

            WriteMessage(new HostMessage
            {
                Type = "ack",
                ReqId = reqId,
                Ok = true
            });
        }
        catch (Exception ex)
        {
            WriteMessage(new HostMessage
            {
                Type = "ack",
                ReqId = reqId,
                Ok = false,
                Error = ex.Message
            });
        }
    }

    private static void HandleSpeakOnSta(HostCommand command, long capturedEpoch)
    {
        if (_stopRequested || Volatile.Read(ref _cancelEpoch) != capturedEpoch)
        {
            return;
        }

        var correlation = new PromptCorrelation(
            command.TokenId ?? Guid.NewGuid().ToString("D"),
            command.SessionId ?? 0,
            command.BlockIndex ?? 0,
            command.ChunkIndex ?? 0);

        var prepared = PrepareForSapi(command.Text);
        if (string.IsNullOrWhiteSpace(prepared))
        {
            EmitSpeakCompleted(correlation, cancelled: false, error: null);
            return;
        }

        try
        {
            if (_voice is null)
            {
                throw new InvalidOperationException("Синтезатор x86 COM SAPI.SpVoice не инициализирован.");
            }

            if (_isPaused)
            {
                _voice.Resume();
                _isPaused = false;
            }

            _voice.Rate = _rate;
            ApplyVolumeOnSta();
            _voice.Speak(prepared, SvsfAsync | SvsfPurgeBeforeSpeak | SvsfIsNotXml);
            _activeCorrelation = correlation;
            _activeSpeakStartedTick = Environment.TickCount64;
        }
        catch (Exception ex)
        {
            _activeCorrelation = null;
            EmitSpeakCompleted(correlation, cancelled: false, error: ex.Message);
        }
    }

    private static void ApplyVolumeOnSta()
    {
        Interlocked.Exchange(ref _volumeUpdatePending, 0);
        var clamped = Volatile.Read(ref _volume);

        if (HostAudioVolume.TrySetCurrentProcessVolume(clamped, out var updatedActiveSession))
        {
            _pendingActiveSessionVolumeSync = !updatedActiveSession;
            if (_voice is not null)
            {
                try { _voice.Volume = 100; } catch { /* игнорируем */ }
            }

            return;
        }

        _pendingActiveSessionVolumeSync = false;
        if (_voice is not null)
        {
            try { _voice.Volume = clamped; } catch { /* игнорируем */ }
        }
    }

    private static void PurgeSpeechOnSta(bool emitCancelled)
    {
        var cancelled = _activeCorrelation;
        _activeCorrelation = null;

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
            catch
            {
                _isPaused = false;
            }
        }

        if (emitCancelled && cancelled is not null)
        {
            EmitSpeakCompleted(cancelled, cancelled: true, error: null);
        }
    }

    private static string PrepareForSapi(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var prepared = new StringBuilder(text.Length + 64);
        foreach (var rawLine in text.Split(LineSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (rawLine.Length == 0)
            {
                continue;
            }

            prepared.Append(rawLine);
            if (Array.IndexOf(TerminalPunctuation, rawLine[^1]) < 0)
            {
                prepared.Append('.');
            }

            prepared.Append(' ');
        }

        if (prepared.Length == 0)
        {
            return string.Empty;
        }

        var safe = new StringBuilder(prepared.Length + 64);
        var sentenceStart = 0;
        var lastSpace = -1;

        for (var i = 0; i < prepared.Length; i++)
        {
            var ch = prepared[i];
            safe.Append(ch);

            if (char.IsWhiteSpace(ch))
            {
                if (safe.Length >= 2 && safe[^2] == '.')
                {
                    sentenceStart = safe.Length;
                    lastSpace = -1;
                }
                else
                {
                    lastSpace = safe.Length - 1;
                }
            }

            if (safe.Length - sentenceStart > MaxSileroSentenceLength)
            {
                if (lastSpace > sentenceStart)
                {
                    safe.Insert(lastSpace, '.');
                    sentenceStart = lastSpace + 2;
                }
                else
                {
                    safe.Append(". ");
                    sentenceStart = safe.Length;
                }

                lastSpace = -1;
            }
        }

        return safe.ToString().Trim();
    }

    private static string TryGetAttribute(dynamic token, string attributeName)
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

    private static string ParseSapiLanguageToCulture(string? rawLanguage)
    {
        if (string.IsNullOrWhiteSpace(rawLanguage))
        {
            return string.Empty;
        }

        foreach (var part in rawLanguage.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(part, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var lcid) && lcid > 0)
            {
                try
                {
                    return CultureInfo.GetCultureInfo(lcid).Name;
                }
                catch (CultureNotFoundException)
                {
                    // Пробуем следующий код.
                }
            }
        }

        return string.Empty;
    }

    private static void CleanupComOnSta()
    {
        try
        {
            PurgeSpeechOnSta(emitCancelled: false);
        }
        catch
        {
            // Игнорируем.
        }

        TokensByName.Clear();
        TokensById.Clear();

        if (_voice is not null)
        {
            try
            {
                Marshal.FinalReleaseComObject((object)_voice);
            }
            catch
            {
                // Игнорируем.
            }

            _voice = null;
        }
    }

    private static void PostToSta(Action action)
    {
        StaQueue.Enqueue(action);
        try
        {
            StaSignal.Set();
        }
        catch
        {
            // Игнорируем.
        }
    }

    private static void ShutdownSta(Thread staThread)
    {
        _stopRequested = true;
        Interlocked.Increment(ref _cancelEpoch);
        try
        {
            StaSignal.Set();
        }
        catch
        {
            // Игнорируем.
        }

        if (staThread.IsAlive)
        {
            staThread.Join(millisecondsTimeout: 1500);
        }
    }

    private static void EmitSpeakCompleted(PromptCorrelation correlation, bool cancelled, string? error)
    {
        WriteMessage(new HostMessage
        {
            Type = "speak_completed",
            TokenId = correlation.TokenId,
            SessionId = correlation.SessionId,
            BlockIndex = correlation.BlockIndex,
            ChunkIndex = correlation.ChunkIndex,
            Cancelled = cancelled,
            Error = error
        });
    }

    private static void WriteMessage(HostMessage message)
    {
        var json = JsonSerializer.Serialize(message, JsonOptions);
        lock (StdoutLock)
        {
            Console.Out.WriteLine(json);
            Console.Out.Flush();
        }
    }

    private static void StartParentWatchdogIfRequested(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--parent-pid", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(args[i + 1], out var parentPid)
                && parentPid > 0)
            {
                _ = Task.Run(() =>
                {
                    try
                    {
                        using var parent = Process.GetProcessById(parentPid);
                        parent.WaitForExit();
                    }
                    catch
                    {
                        // Родитель уже завершился.
                    }

                    _stopRequested = true;
                    try { StaSignal.Set(); } catch { /* игнорируем */ }
                    Environment.Exit(0);
                });
                break;
            }
        }
    }

    private sealed record PromptCorrelation(string TokenId, long SessionId, int BlockIndex, int ChunkIndex);

    private sealed class HostCommand
    {
        public string Cmd { get; set; } = string.Empty;
        public string? ReqId { get; set; }
        public string? VoiceName { get; set; }
        public int? Rate { get; set; }
        public int? Volume { get; set; }
        public string? TokenId { get; set; }
        public long? SessionId { get; set; }
        public int? BlockIndex { get; set; }
        public int? ChunkIndex { get; set; }
        public string? Text { get; set; }
    }

    private sealed class VoiceDto
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string CultureName { get; set; } = string.Empty;
        public string Gender { get; set; } = string.Empty;
        public string Age { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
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
