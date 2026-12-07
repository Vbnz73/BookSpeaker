using BookSpeaker.Core.Models;

namespace BookSpeaker.Core.Text;

/// <summary>
/// Результат поиска фрагмента внутри одного текстового блока книги.
/// Индексы символов отсчитываются от начала исходного текста блока.
/// </summary>
public sealed record BookTextSearchMatch(int BlockIndex, int CharacterIndex, int Length);

/// <summary>
/// Поиск по тексту книги без изменения позиции чтения и состояния озвучивания.
/// Поиск выполняется внутри каждого блока; переходы через границы абзацев не объединяются.
/// </summary>
public static class BookTextSearch
{
    public static IReadOnlyList<BookTextSearchMatch> Find(BookDocument document, string query)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (string.IsNullOrWhiteSpace(query))
            return Array.Empty<BookTextSearchMatch>();

        var matches = new List<BookTextSearchMatch>();
        for (var blockIndex = 0; blockIndex < document.Blocks.Count; blockIndex++)
        {
            var text = document.Blocks[blockIndex].Text;
            var searchFrom = 0;
            while (searchFrom <= text.Length - query.Length)
            {
                var foundAt = text.IndexOf(query, searchFrom, StringComparison.OrdinalIgnoreCase);
                if (foundAt < 0)
                    break;
                matches.Add(new BookTextSearchMatch(blockIndex, foundAt, query.Length));
                searchFrom = foundAt + query.Length;
            }
        }
        return matches;
    }

    public static BookTextSearchMatch? FindNext(IReadOnlyList<BookTextSearchMatch> matches, int currentMatchIndex)
    {
        ArgumentNullException.ThrowIfNull(matches);
        if (matches.Count == 0)
            return null;
        var nextIndex = currentMatchIndex < 0 ? 0 : (currentMatchIndex + 1) % matches.Count;
        return matches[nextIndex];
    }

    public static BookTextSearchMatch? FindPrevious(IReadOnlyList<BookTextSearchMatch> matches, int currentMatchIndex)
    {
        ArgumentNullException.ThrowIfNull(matches);
        if (matches.Count == 0)
            return null;
        var previousIndex = currentMatchIndex < 0
            ? matches.Count - 1
            : (currentMatchIndex - 1 + matches.Count) % matches.Count;
        return matches[previousIndex];
    }
}
