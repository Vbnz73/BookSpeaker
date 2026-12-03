using BookSpeaker.Core.Models;

namespace BookSpeaker.Core.Speech;

/// <summary>
/// Токен сопоставления запущенного речевого задания (Prompt) и активной сессии контроллера.
/// Используется для отбрасывания запоздалых событий отменённого воспроизведения.
/// </summary>
public sealed record SpeechPromptToken(
    Guid TokenId,
    long SessionId,
    int BlockIndex,
    int ChunkIndex);

public sealed class SpeechCompletedEventArgs : EventArgs
{
    public SpeechCompletedEventArgs(SpeechPromptToken promptToken, bool cancelled, Exception? error)
    {
        PromptToken = promptToken;
        Cancelled = cancelled;
        Error = error;
    }

    public SpeechPromptToken PromptToken { get; }
    public bool Cancelled { get; }
    public Exception? Error { get; }
}

/// <summary>
/// Подменяемый интерфейс локального речевого движка (SAPI5 в production, mock в тестах).
/// </summary>
public interface ISpeechEngine : IDisposable
{
    IReadOnlyList<VoiceDescriptor> GetInstalledVoices();

    string? CurrentVoiceName { get; }

    int Rate { get; set; }

    int Volume { get; set; }

    void SelectVoice(string voiceName);

    SpeechPromptToken SpeakAsync(string text, long sessionId, int blockIndex, int chunkIndex);

    void SpeakAsyncCancelAll();

    void Pause();

    void Resume();

    event EventHandler<SpeechCompletedEventArgs>? SpeakCompleted;
}

public sealed record PlaybackSnapshot(
    PlaybackState State,
    int CurrentBlockIndex,
    int CurrentChunkIndex,
    int TotalChunksInCurrentBlock,
    string? ErrorMessage);

public sealed class PlaybackStateChangedEventArgs : EventArgs
{
    public PlaybackStateChangedEventArgs(PlaybackSnapshot snapshot)
    {
        Snapshot = snapshot;
    }

    public PlaybackSnapshot Snapshot { get; }
}

public sealed class CurrentBlockChangedEventArgs : EventArgs
{
    public CurrentBlockChangedEventArgs(int blockIndex)
    {
        BlockIndex = blockIndex;
    }

    public int BlockIndex { get; }
}

/// <summary>
/// Интерфейс контроллера чтения книги.
/// </summary>
public interface ISpeechPlaybackController : IDisposable
{
    PlaybackState State { get; }
    int CurrentBlockIndex { get; }
    string? LastErrorMessage { get; }
    BookDocument? CurrentDocument { get; }

    void LoadDocument(BookDocument? document, int initialBlockIndex = 0);
    void PlayFrom(int blockIndex);
    void Pause();
    void Resume();
    void Stop();
    void NextBlock();
    void PreviousBlock();

    void SetVoice(string voiceName);
    void SetRate(int rate);
    void SetVolume(int volume);
    void SpeakTestPhrase(string text);

    event EventHandler<PlaybackStateChangedEventArgs>? StateChanged;
    event EventHandler<CurrentBlockChangedEventArgs>? CurrentBlockChanged;
}
