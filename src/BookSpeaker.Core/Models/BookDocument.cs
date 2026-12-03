namespace BookSpeaker.Core.Models;

/// <summary>
/// Единая модель загруженной электронной книги.
/// </summary>
public sealed class BookDocument
{
    public required string Id { get; init; }
    public required string SourcePath { get; init; }
    public required string Title { get; init; }
    public IReadOnlyList<string> Authors { get; init; } = Array.Empty<string>();
    public IReadOnlyList<BookChapter> Chapters { get; init; } = Array.Empty<BookChapter>();
    public IReadOnlyList<BookBlock> Blocks { get; init; } = Array.Empty<BookBlock>();

    /// <summary>
    /// Примечания (например, body name="notes" в FB2), сохранённые отдельно от основного потока чтения.
    /// </summary>
    public IReadOnlyList<BookBlock> NotesBlocks { get; init; } = Array.Empty<BookBlock>();

    /// <summary>
    /// Имя файла внутри архива (для .fb2.zip), если книга загружена из архива.
    /// </summary>
    public string? ArchiveEntryName { get; init; }

    /// <summary>
    /// Имя кодировки исходного файла (для TXT или XML), если применимо.
    /// </summary>
    public string? SourceEncodingName { get; init; }

    /// <summary>
    /// Отпечаток исходного файла для проверки изменений при восстановлении позиции.
    /// </summary>
    public BookFileFingerprint? Fingerprint { get; init; }

    /// <summary>
    /// Вычисляет прогресс чтения строго по позиции в тексте (в процентах от 0 до 100).
    /// Не является оценкой оставшегося времени озвучивания.
    /// </summary>
    public double CalculateTextPositionPercent(int currentBlockIndex)
    {
        if (Blocks.Count == 0)
        {
            return 0.0;
        }

        var clamped = Math.Clamp(currentBlockIndex, 0, Blocks.Count - 1);
        if (Blocks.Count == 1)
        {
            return 100.0;
        }

        long totalChars = 0;
        long charsBeforeCurrent = 0;
        for (var i = 0; i < Blocks.Count; i++)
        {
            var len = Math.Max(1, Blocks[i].Text.Length);
            totalChars += len;
            if (i < clamped)
            {
                charsBeforeCurrent += len;
            }
        }

        if (totalChars == 0)
        {
            return Math.Round((double)(clamped + 1) / Blocks.Count * 100.0, 1);
        }

        var currentLen = Math.Max(1, Blocks[clamped].Text.Length);
        if (clamped == Blocks.Count - 1)
        {
            return 100.0;
        }

        // Позиция начала текущего абзаца, либо доля до конца блока — отображаем честно до 100% на последнем блоке.
        var percent = (double)(charsBeforeCurrent + currentLen) / totalChars * 100.0;
        return Math.Round(Math.Clamp(percent, 0.0, 100.0), 1);
    }

    public string GetStorageKey()
    {
        var normalizedPath = Path.GetFullPath(SourcePath).ToUpperInvariant();
        return string.IsNullOrWhiteSpace(ArchiveEntryName)
            ? normalizedPath
            : $"{normalizedPath}::{ArchiveEntryName.Trim().ToUpperInvariant()}";
    }
}
