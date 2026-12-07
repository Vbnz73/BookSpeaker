using System.Security.Cryptography;
using System.Text;

namespace BookSpeaker.Core.Models;

/// <summary>
/// Закладка привязана к книге и содержимому блока, а не только к его порядковому номеру.
/// Номер блока используется как подсказка для быстрого восстановления позиции.
/// </summary>
public sealed record BookBookmark(
    Guid Id,
    string BookStorageKey,
    string Title,
    string? Note,
    int BlockIndexHint,
    string BlockTextHash,
    string BlockTextExcerpt,
    string? ChapterId,
    DateTime CreatedUtc)
{
    public static BookBookmark Create(
        BookDocument document,
        int blockIndex,
        string title,
        string? note = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (blockIndex < 0 || blockIndex >= document.Blocks.Count)
            throw new ArgumentOutOfRangeException(nameof(blockIndex));
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        var block = document.Blocks[blockIndex];
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(block.Text)));
        var excerpt = block.Text.Length <= 180 ? block.Text : block.Text[..180];

        return new BookBookmark(
            Guid.NewGuid(),
            document.GetStorageKey(),
            title.Trim(),
            string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            blockIndex,
            hash,
            excerpt,
            block.ChapterId,
            DateTime.UtcNow);
    }
}
