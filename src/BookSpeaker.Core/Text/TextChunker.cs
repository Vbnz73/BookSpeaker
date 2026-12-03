using BookSpeaker.Core.Models;

namespace BookSpeaker.Core.Text;

/// <summary>
/// Делит очень длинные текстовые блоки на ограниченные речевые фрагменты
/// с сохранением привязки к исходному абзацу.
/// </summary>
public static class TextChunker
{
    public const int DefaultMaxChunkLength = 600;

    private static readonly char[] SentenceEndings = ['.', '!', '?', '…', ';'];

    public static IReadOnlyList<SpeechChunk> SplitBlock(
        int blockIndex,
        string? text,
        int maxChunkLength = DefaultMaxChunkLength)
    {
        if (maxChunkLength < 20)
        {
            throw new ArgumentOutOfRangeException(nameof(maxChunkLength), "Максимальная длина фрагмента должна быть не менее 20 символов.");
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<SpeechChunk>();
        }

        var normalized = text.Trim();
        if (normalized.Length <= maxChunkLength)
        {
            return [new SpeechChunk(blockIndex, 0, 1, normalized)];
        }

        var rawParts = new List<string>();
        var offset = 0;

        while (offset < normalized.Length)
        {
            while (offset < normalized.Length && char.IsWhiteSpace(normalized[offset]))
            {
                offset++;
            }

            if (offset >= normalized.Length)
            {
                break;
            }

            var remaining = normalized.Length - offset;
            if (remaining <= maxChunkLength)
            {
                var tail = normalized[offset..].Trim();
                if (tail.Length > 0)
                {
                    rawParts.Add(tail);
                }

                break;
            }

            var splitLength = FindBestSplitLength(normalized, offset, maxChunkLength);
            var segment = normalized.Substring(offset, splitLength).Trim();
            if (segment.Length > 0)
            {
                rawParts.Add(segment);
            }

            offset += splitLength;
        }

        var chunks = new List<SpeechChunk>(rawParts.Count);
        for (var i = 0; i < rawParts.Count; i++)
        {
            chunks.Add(new SpeechChunk(blockIndex, i, rawParts.Count, rawParts[i]));
        }

        return chunks;
    }

    private static int FindBestSplitLength(string text, int startIndex, int maxLength)
    {
        var minPreferred = Math.Max(1, maxLength / 3);
        var maxEnd = startIndex + maxLength;

        // 1. Предпочитаем границу предложения (знак препинания + пробел или закрывающая кавычка/скобка).
        for (var i = maxEnd - 1; i >= startIndex + minPreferred; i--)
        {
            var ch = text[i];
            if (Array.IndexOf(SentenceEndings, ch) >= 0)
            {
                var nextIndex = i + 1;
                while (nextIndex < maxEnd && (text[nextIndex] is '"' or '»' or ')' or ']' or '\''))
                {
                    nextIndex++;
                }

                if (nextIndex >= text.Length || char.IsWhiteSpace(text[nextIndex]))
                {
                    return nextIndex - startIndex;
                }
            }
        }

        // 2. Граница по запятой или двоеточию с пробелом.
        for (var i = maxEnd - 1; i >= startIndex + minPreferred; i--)
        {
            if (text[i] is ',' or ':' or '—' or '–')
            {
                var nextIndex = i + 1;
                if (nextIndex < text.Length && char.IsWhiteSpace(text[nextIndex]))
                {
                    return nextIndex - startIndex;
                }
            }
        }

        // 3. Граница слова (пробел/перевод строки).
        for (var i = maxEnd; i > startIndex; i--)
        {
            if (i < text.Length && char.IsWhiteSpace(text[i]))
            {
                return i - startIndex;
            }
        }

        // 4. Жёсткое разбиение, если единое слово длиннее лимита.
        return maxLength;
    }
}
