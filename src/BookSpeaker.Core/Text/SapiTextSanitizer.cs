using System.Text;

namespace BookSpeaker.Core.Text;

/// <summary>
/// Подготавливает текст для безопасного озвучивания через COM SAPI5,
/// включая движок Silero TTS SAPI5.
/// </summary>
/// <remarks>
/// Движок Silero TTS SAPI5 делит текст на предложения только по точке:
/// слишком длинные фрагменты без точки (~900+ символов) вызывают ошибку или падение DLL.
/// Санитизация добавляет точку в конце строк без конечной пунктуации и вставляет
/// точки на границах слов в участках длиннее <see cref="DefaultMaxSentenceLength"/> символов.
/// </remarks>
public static class SapiTextSanitizer
{
    public const int DefaultMaxSentenceLength = 400;

    private static readonly char[] LineSeparators = ['\r', '\n'];
    private static readonly char[] TerminalPunctuation = ['.', '!', '?', '…'];

    public static string PrepareForSapi(string? text, int maxSentenceLength = DefaultMaxSentenceLength)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        if (maxSentenceLength < 40)
        {
            throw new ArgumentOutOfRangeException(nameof(maxSentenceLength), "Максимальная длина предложения должна быть не менее 40 символов.");
        }

        var prepared = new StringBuilder(text.Length + 64);
        foreach (var rawLine in text.Split(LineSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (rawLine.Length == 0)
            {
                continue;
            }

            prepared.Append(rawLine);
            if (Array.IndexOf(TerminalPunctuation, rawLine[^1]) < 0)
            {
                prepared.Append('.');
            }

            prepared.Append(' ');
        }

        if (prepared.Length == 0)
        {
            return string.Empty;
        }

        var safe = new StringBuilder(prepared.Length + 64);
        var sentenceStart = 0;
        var lastSpace = -1;

        for (var i = 0; i < prepared.Length; i++)
        {
            var ch = prepared[i];
            safe.Append(ch);

            if (char.IsWhiteSpace(ch))
            {
                if (safe.Length >= 2 && safe[^2] == '.')
                {
                    sentenceStart = safe.Length;
                    lastSpace = -1;
                }
                else
                {
                    lastSpace = safe.Length - 1;
                }
            }

            if (safe.Length - sentenceStart > maxSentenceLength)
            {
                if (lastSpace > sentenceStart)
                {
                    safe.Insert(lastSpace, '.');
                    sentenceStart = lastSpace + 2;
                }
                else
                {
                    safe.Append(". ");
                    sentenceStart = safe.Length;
                }

                lastSpace = -1;
            }
        }

        return safe.ToString().Trim();
    }
}
