using BookSpeaker.Core.Models;

namespace BookSpeaker.Core.Storage;

public sealed record SettingsLoadResult(
    AppSettings Settings,
    bool WasCorrupted,
    string? WarningMessage);

public interface ISettingsStore
{
    Task<SettingsLoadResult> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);
    void SaveSync(AppSettings settings);
}
