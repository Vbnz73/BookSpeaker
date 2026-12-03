namespace BookSpeaker.App.Services;

/// <summary>
/// Сервис безопасной передачи обновлений в UI-поток WPF.
/// </summary>
public interface IDispatcherService
{
    bool CheckAccess();
    void Post(Action action);
    Task InvokeAsync(Action action);
}
