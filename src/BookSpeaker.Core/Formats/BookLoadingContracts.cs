using BookSpeaker.Core.Models;

namespace BookSpeaker.Core.Formats;

/// <summary>
/// Ограничения безопасности при чтении архивов .fb2.zip.
/// </summary>
public sealed record ArchiveSecurityLimits(
    int MaxEntries = 200,
    long MaxTotalUncompressedBytes = 100L * 1024 * 1024,
    long MaxSingleEntryUncompressedBytes = 50L * 1024 * 1024);

/// <summary>
/// Параметры загрузки файла книги.
/// </summary>
public sealed record BookLoadOptions(
    string? ArchiveEntryName = null,
    string? EncodingName = null,
    ArchiveSecurityLimits? ArchiveLimits = null);

public enum BookLoadStatus
{
    Success,
    RequiresArchiveEntrySelection,
    RequiresEncodingSelection
}

public sealed record ArchiveBookEntry(
    string EntryFullName,
    string DisplayName,
    long UncompressedSizeBytes);

public sealed record EncodingOption(
    string WebName,
    string DisplayName);

public sealed class BookLoadResult
{
    public required BookLoadStatus Status { get; init; }
    public BookDocument? Document { get; init; }
    public IReadOnlyList<ArchiveBookEntry> AvailableArchiveEntries { get; init; } = Array.Empty<ArchiveBookEntry>();
    public IReadOnlyList<EncodingOption> SuggestedEncodings { get; init; } = Array.Empty<EncodingOption>();
    public string? Message { get; init; }

    public static BookLoadResult Success(BookDocument document) =>
        new()
        {
            Status = BookLoadStatus.Success,
            Document = document
        };

    public static BookLoadResult ArchiveSelectionRequired(IReadOnlyList<ArchiveBookEntry> entries, string? message = null) =>
        new()
        {
            Status = BookLoadStatus.RequiresArchiveEntrySelection,
            AvailableArchiveEntries = entries,
            Message = message ?? "В архиве найдено несколько книг FB2. Выберите нужный файл."
        };

    public static BookLoadResult EncodingSelectionRequired(IReadOnlyList<EncodingOption> encodings, string? message = null) =>
        new()
        {
            Status = BookLoadStatus.RequiresEncodingSelection,
            SuggestedEncodings = encodings,
            Message = message ?? "Файл не содержит BOM и не является корректным UTF-8. Выберите кодировку вручную."
        };
}

/// <summary>
/// Загрузчик конкретного формата книг.
/// </summary>
public interface IBookFormatLoader
{
    bool CanLoad(string filePath);

    Task<BookLoadResult> LoadAsync(
        string filePath,
        BookLoadOptions? options = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Единая точка загрузки книг с выбором подходящего загрузчика по формату.
/// </summary>
public interface IBookLoader
{
    bool IsSupported(string filePath);

    Task<BookLoadResult> LoadAsync(
        string filePath,
        BookLoadOptions? options = null,
        CancellationToken cancellationToken = default);
}
