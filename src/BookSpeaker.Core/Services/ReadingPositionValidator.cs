using System.Security.Cryptography;
using System.Text;
using BookSpeaker.Core.Models;

namespace BookSpeaker.Core.Services;

public enum PositionValidationStatus
{
    NoSavedPosition,
    Valid,
    FileModifiedPositionMatched,
    FileModifiedPositionClamped,
    FileModifiedResetToStart
}

public sealed record PositionValidationResult(
    PositionValidationStatus Status,
    int ResolvedBlockIndex,
    string? WarningMessage);

/// <summary>
/// Проверяет сохранённую позицию чтения при повторном открытии файла книги,
/// включая обнаружение изменений исходного файла.
/// </summary>
public static class ReadingPositionValidator
{
    public static string ComputeBlockHash(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static ReadingPosition CreatePosition(BookDocument document, int blockIndex)
    {
        ArgumentNullException.ThrowIfNull(document);

        var clampedIndex = document.Blocks.Count == 0
            ? 0
            : Math.Clamp(blockIndex, 0, document.Blocks.Count - 1);

        var blockHash = document.Blocks.Count > 0
            ? ComputeBlockHash(document.Blocks[clampedIndex].Text)
            : null;

        return new ReadingPosition
        {
            SourcePath = document.SourcePath,
            ArchiveEntryName = document.ArchiveEntryName,
            SourceEncodingName = document.SourceEncodingName,
            BookTitle = document.Title,
            BlockIndex = clampedIndex,
            TotalBlocks = document.Blocks.Count,
            BlockTextHash = blockHash,
            FileFingerprint = document.Fingerprint,
            UpdatedAtUtc = DateTime.UtcNow
        };
    }

    public static PositionValidationResult Validate(BookDocument document, ReadingPosition? saved)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (document.Blocks.Count == 0)
        {
            return new PositionValidationResult(PositionValidationStatus.NoSavedPosition, 0, null);
        }

        if (saved is null)
        {
            return new PositionValidationResult(PositionValidationStatus.NoSavedPosition, 0, null);
        }

        var fileUnchanged = document.Fingerprint is not null
            && saved.FileFingerprint is not null
            && document.Fingerprint.MatchesContent(saved.FileFingerprint);

        if (fileUnchanged)
        {
            var index = Math.Clamp(saved.BlockIndex, 0, document.Blocks.Count - 1);
            return new PositionValidationResult(PositionValidationStatus.Valid, index, null);
        }

        // Файл изменился (или ранее отпечаток не сохранялся): проверяем сохранённый абзац по хэшу текста.
        var hasSavedFingerprint = saved.FileFingerprint is not null && document.Fingerprint is not null;

        if (!string.IsNullOrEmpty(saved.BlockTextHash))
        {
            if (saved.BlockIndex >= 0
                && saved.BlockIndex < document.Blocks.Count
                && string.Equals(
                    ComputeBlockHash(document.Blocks[saved.BlockIndex].Text),
                    saved.BlockTextHash,
                    StringComparison.OrdinalIgnoreCase))
            {
                var warning = hasSavedFingerprint
                    ? "Файл книги был изменён с последнего открытия. Сохранённый абзац найден и позиция подтверждена."
                    : null;
                return new PositionValidationResult(
                    hasSavedFingerprint ? PositionValidationStatus.FileModifiedPositionMatched : PositionValidationStatus.Valid,
                    saved.BlockIndex,
                    warning);
            }

            // Попробуем найти ближайший совпадающий абзац в документе.
            var bestMatch = -1;
            var bestDistance = int.MaxValue;
            for (var i = 0; i < document.Blocks.Count; i++)
            {
                if (string.Equals(
                    ComputeBlockHash(document.Blocks[i].Text),
                    saved.BlockTextHash,
                    StringComparison.OrdinalIgnoreCase))
                {
                    var distance = Math.Abs(i - saved.BlockIndex);
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        bestMatch = i;
                    }
                }
            }

            if (bestMatch >= 0)
            {
                return new PositionValidationResult(
                    PositionValidationStatus.FileModifiedPositionMatched,
                    bestMatch,
                    $"Файл книги был изменён. Сохранённый абзац найден на новой позиции (абзац {bestMatch + 1}).");
            }
        }

        if (saved.BlockIndex >= 0 && saved.BlockIndex < document.Blocks.Count)
        {
            return new PositionValidationResult(
                PositionValidationStatus.FileModifiedPositionClamped,
                saved.BlockIndex,
                "Файл книги был изменён. Текст сохранённого абзаца отличается; позиция восстановлена по номеру абзаца.");
        }

        return new PositionValidationResult(
            PositionValidationStatus.FileModifiedResetToStart,
            0,
            "Файл книги был изменён, и прежняя позиция вышла за пределы текста. Чтение сброшено на начало книги.");
    }
}
