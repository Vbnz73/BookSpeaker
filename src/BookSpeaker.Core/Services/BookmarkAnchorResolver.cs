using System.Security.Cryptography;
using System.Text;
using BookSpeaker.Core.Models;

namespace BookSpeaker.Core.Services;

/// <summary>
/// Восстанавливает закладку после изменения книги: сначала по отпечатку блока,
/// затем по фрагменту текста и главе. При неоднозначности не отправляет читателя наугад.
/// </summary>
public static class BookmarkAnchorResolver
{
    public static BookmarkResolution Resolve(BookDocument document, BookBookmark bookmark)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(bookmark);

        if (document.Blocks.Count == 0)
            return new BookmarkResolution(null, false, "В книге нет текстовых блоков.");

        if (bookmark.BlockIndexHint >= 0 && bookmark.BlockIndexHint < document.Blocks.Count
            && HasHash(document.Blocks[bookmark.BlockIndexHint].Text, bookmark.BlockTextHash))
        {
            return new BookmarkResolution(bookmark.BlockIndexHint, true, null);
        }

        var hashMatches = document.Blocks
            .Select((block, index) => new { block, index })
            .Where(item => HasHash(item.block.Text, bookmark.BlockTextHash))
            .Where(item => bookmark.ChapterId is null
                || string.Equals(item.block.ChapterId, bookmark.ChapterId, StringComparison.Ordinal))
            .Select(item => item.index)
            .ToArray();

        if (hashMatches.Length == 1)
            return new BookmarkResolution(hashMatches[0], false, "Закладка найдена по содержимому абзаца.");

        if (hashMatches.Length > 1)
        {
            var nearest = hashMatches
                .Select(index => new { Index = index, Distance = Math.Abs(index - bookmark.BlockIndexHint) })
                .OrderBy(item => item.Distance)
                .ToArray();

            if (nearest.Length == 1 || nearest[0].Distance < nearest[1].Distance)
                return new BookmarkResolution(nearest[0].Index, false, "Закладка восстановлена по ближайшему совпадающему абзацу.");
        }

        if (!string.IsNullOrWhiteSpace(bookmark.BlockTextExcerpt))
        {
            var excerptMatches = document.Blocks
                .Select((block, index) => new { block, index })
                .Where(item => item.block.Text.StartsWith(bookmark.BlockTextExcerpt, StringComparison.Ordinal))
                .Where(item => bookmark.ChapterId is null
                    || string.Equals(item.block.ChapterId, bookmark.ChapterId, StringComparison.Ordinal))
                .Select(item => item.index)
                .ToArray();

            if (excerptMatches.Length == 1)
                return new BookmarkResolution(excerptMatches[0], false, "Закладка восстановлена по сохранённому фрагменту текста.");
        }

        return new BookmarkResolution(null, false,
            "Не удалось однозначно найти прежний абзац. Книга могла быть изменена.");
    }

    private static bool HasHash(string text, string expectedHash)
    {
        if (string.IsNullOrWhiteSpace(expectedHash))
            return false;

        var actual = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        return string.Equals(actual, expectedHash, StringComparison.OrdinalIgnoreCase);
    }
}
