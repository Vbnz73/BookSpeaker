namespace BookSpeaker.Core.Models;

/// <summary>
/// Состояния контроллера воспроизведения речи.
/// </summary>
public enum PlaybackState
{
    Idle,
    Playing,
    Paused,
    Stopping,
    Error
}
