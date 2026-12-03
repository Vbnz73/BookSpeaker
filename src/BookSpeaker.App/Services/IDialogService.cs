using BookSpeaker.Core.Formats;
using BookSpeaker.Speech;

namespace BookSpeaker.App.Services;

public interface IDialogService
{
    string? PickBookFile();
    ArchiveBookEntry? PickArchiveEntry(string archivePath, IReadOnlyList<ArchiveBookEntry> entries);
    EncodingOption? PickEncoding(string filePath, IReadOnlyList<EncodingOption> encodings);
    void ShowDiagnostics(DiagnosticsSnapshot snapshot);
    void ShowError(string title, string message);
    void ShowWarning(string title, string message);
}
