using BookSpeaker.Core.Models;
using BookSpeaker.Core.Speech;

namespace BookSpeaker.Speech.Tests;

internal sealed record SpokenCall(
    string Text,
    string? VoiceName,
    SpeechPromptToken Token);

/// <summary>
/// Подменяемый детерминированный речевой движок для юнит-тестов без реального SAPI5.
/// </summary>
internal sealed class FakeSpeechEngine : ISpeechEngine
{
    private readonly List<VoiceDescriptor> _voices;
    private readonly List<SpokenCall> _spokenCalls = new();
    private readonly HashSet<Guid> _activeTokens = new();

    public FakeSpeechEngine(IEnumerable<VoiceDescriptor>? voices = null)
    {
        _voices = voices?.ToList() ??
        [
            new VoiceDescriptor("v1", "Voice One", "ru-RU", "Female", "Adult", "Test voice 1", true),
            new VoiceDescriptor("v2", "Voice Two", "ru-RU", "Male", "Adult", "Test voice 2", true)
        ];

        CurrentVoiceName = _voices.FirstOrDefault()?.Name;
    }

    public event EventHandler<SpeechCompletedEventArgs>? SpeakCompleted;

    public IReadOnlyList<SpokenCall> SpokenCalls => _spokenCalls;
    public int CancelAllCallCount { get; private set; }
    public int PauseCallCount { get; private set; }
    public int ResumeCallCount { get; private set; }
    public int MaxConcurrentUtterances { get; private set; }
    public bool IsPaused { get; private set; }
    public bool IsDisposed { get; private set; }
    public bool ThrowOnNextSpeak { get; set; }

    public string? CurrentVoiceName { get; private set; }
    public int Rate { get; set; }
    public int Volume { get; set; } = 100;

    public SpeechPromptToken? LastToken => _spokenCalls.Count > 0 ? _spokenCalls[^1].Token : null;

    public IReadOnlyList<VoiceDescriptor> GetInstalledVoices() => _voices;

    public void SelectVoice(string voiceName)
    {
        var voice = _voices.FirstOrDefault(v =>
            string.Equals(v.Id, voiceName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(v.Name, voiceName, StringComparison.OrdinalIgnoreCase));
        if (voice is null)
            throw new ArgumentException($"Голос «{voiceName}» не найден.", nameof(voiceName));

        CurrentVoiceName = voice.Name;
    }

    public SpeechPromptToken SpeakAsync(string text, long sessionId, int blockIndex, int chunkIndex)
    {
        if (ThrowOnNextSpeak)
        {
            ThrowOnNextSpeak = false;
            throw new InvalidOperationException("Имитация сбоя речевого движка.");
        }

        var token = new SpeechPromptToken(Guid.NewGuid(), sessionId, blockIndex, chunkIndex);
        _activeTokens.Add(token.TokenId);
        if (_activeTokens.Count > MaxConcurrentUtterances)
        {
            MaxConcurrentUtterances = _activeTokens.Count;
        }

        _spokenCalls.Add(new SpokenCall(text, CurrentVoiceName, token));
        return token;
    }

    public void SpeakAsyncCancelAll()
    {
        CancelAllCallCount++;
        _activeTokens.Clear();
        IsPaused = false;
    }

    public void Pause()
    {
        PauseCallCount++;
        IsPaused = true;
    }

    public void Resume()
    {
        ResumeCallCount++;
        IsPaused = false;
    }

    public void CompleteToken(SpeechPromptToken token, bool cancelled = false, Exception? error = null)
    {
        _activeTokens.Remove(token.TokenId);
        SpeakCompleted?.Invoke(this, new SpeechCompletedEventArgs(token, cancelled, error));
    }

    public void CompleteLast(bool cancelled = false, Exception? error = null)
    {
        var token = LastToken ?? throw new InvalidOperationException("Нет запущенных речевых заданий.");
        CompleteToken(token, cancelled, error);
    }

    public void Dispose()
    {
        IsDisposed = true;
        _activeTokens.Clear();
    }
}
