using System.Text;
using BookSpeaker.Core.Formats;
using BookSpeaker.Core.Models;

namespace BookSpeaker.Formats.Loaders;

/// <summary>
/// Загрузчик текстовых файлов (.txt) с поддержкой BOM, строгой проверкой UTF-8
/// и явным выбором кодировки (включая Windows-1251) при ошибке декодирования.
/// </summary>
public sealed class TxtBookLoader : IBookFormatLoader
{
    public const long MaxTxtFileSizeBytes = 100L * 1024 * 1024;

    public static readonly IReadOnlyList<EncodingOption> DefaultEncodingOptions =
    [
        new("windows-1251", "Windows-1251 (Кириллица, ANSI)"),
        new("utf-8", "UTF-8 (с заменой ошибочных символов)"),
        new("koi8-r", "KOI8-R (Кириллица)"),
        new("ibm866", "CP866 (Кириллица, DOS)"),
        new("utf-16", "UTF-16 LE"),
        new("utf-16BE", "UTF-16 BE")
    ];

    public bool CanLoad(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        return filePath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<BookLoadResult> LoadAsync(
        string filePath,
        BookLoadOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        EncodingRegistration.EnsureRegistered();

        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("Текстовый файл не найден.", filePath);
        }

        var fileInfo = new FileInfo(filePath);
        if (fileInfo.Length > MaxTxtFileSizeBytes)
        {
            throw new BookFormatException($"Размер текстового файла превышает допустимый лимит ({MaxTxtFileSizeBytes / (1024 * 1024)} МБ).");
        }

        var rawBytes = await File.ReadAllBytesAsync(filePath, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var fingerprint = await BookFileFingerprint.FromFileAsync(filePath, cancellationToken).ConfigureAwait(false);

        string decodedText;
        string usedEncodingName;

        if (!string.IsNullOrWhiteSpace(options?.EncodingName))
        {
            Encoding selectedEncoding;
            try
            {
                selectedEncoding = Encoding.GetEncoding(options.EncodingName);
            }
            catch (ArgumentException ex)
            {
                throw new BookFormatException($"Неизвестная кодировка «{options.EncodingName}».", ex);
            }

            var preamble = selectedEncoding.GetPreamble();
            var offset = StartsWith(rawBytes, preamble) ? preamble.Length : 0;
            decodedText = selectedEncoding.GetString(rawBytes, offset, rawBytes.Length - offset);
            usedEncodingName = selectedEncoding.WebName;
        }
        else if (TryDecodeByBom(rawBytes, out var bomText, out var bomEncodingName))
        {
            decodedText = bomText;
            usedEncodingName = bomEncodingName;
        }
        else
        {
            // Без BOM сначала выполняем строгую проверку UTF-8.
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            try
            {
                decodedText = strictUtf8.GetString(rawBytes);
                usedEncodingName = "utf-8";
            }
            catch (DecoderFallbackException)
            {
                // Не обещаем безошибочное автоопределение — предлагаем пользователю выбрать кодировку.
                return BookLoadResult.EncodingSelectionRequired(DefaultEncodingOptions);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        var blocks = SplitIntoBlocks(decodedText);
        if (blocks.Count == 0)
        {
            throw new BookFormatException("Текстовый файл не содержит текста для чтения.");
        }

        var title = Path.GetFileNameWithoutExtension(filePath);
        var docId = Fb2BookLoader.ComputeDocumentId(filePath, archiveEntryName: null, fingerprint);

        var document = new BookDocument
        {
            Id = docId,
            SourcePath = filePath,
            Title = string.IsNullOrWhiteSpace(title) ? Path.GetFileName(filePath) : title,
            Authors = Array.Empty<string>(),
            Chapters = Array.Empty<BookChapter>(),
            Blocks = blocks,
            NotesBlocks = Array.Empty<BookBlock>(),
            ArchiveEntryName = null,
            SourceEncodingName = usedEncodingName,
            Fingerprint = fingerprint
        };

        return BookLoadResult.Success(document);
    }

    private static bool TryDecodeByBom(byte[] bytes, out string text, out string encodingName)
    {
        // UTF-32 LE (FF FE 00 00) проверяем раньше UTF-16 LE (FF FE)
        if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00)
        {
            var encoding = new UTF32Encoding(bigEndian: false, byteOrderMark: true, throwOnInvalidCharacters: false);
            text = encoding.GetString(bytes, 4, bytes.Length - 4);
            encodingName = "utf-32";
            return true;
        }

        // UTF-32 BE (00 00 FE FF)
        if (bytes.Length >= 4 && bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF)
        {
            var encoding = new UTF32Encoding(bigEndian: true, byteOrderMark: true, throwOnInvalidCharacters: false);
            text = encoding.GetString(bytes, 4, bytes.Length - 4);
            encodingName = "utf-32BE";
            return true;
        }

        // UTF-8 BOM (EF BB BF)
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: false);
            text = encoding.GetString(bytes, 3, bytes.Length - 3);
            encodingName = "utf-8";
            return true;
        }

        // UTF-16 LE (FF FE)
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            var encoding = new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: false);
            text = encoding.GetString(bytes, 2, bytes.Length - 2);
            encodingName = "utf-16";
            return true;
        }

        // UTF-16 BE (FE FF)
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            var encoding = new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: false);
            text = encoding.GetString(bytes, 2, bytes.Length - 2);
            encodingName = "utf-16BE";
            return true;
        }

        text = string.Empty;
        encodingName = string.Empty;
        return false;
    }

    private static bool StartsWith(byte[] data, byte[] prefix)
    {
        if (prefix.Length == 0 || data.Length < prefix.Length)
        {
            return false;
        }

        for (var i = 0; i < prefix.Length; i++)
        {
            if (data[i] != prefix[i])
            {
                return false;
            }
        }

        return true;
    }

    private static IReadOnlyList<BookBlock> SplitIntoBlocks(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<BookBlock>();
        }

        var normalizedNewlines = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var rawLines = normalizedNewlines.Split('\n');

        // Проверяем, используются ли в файле пустые строки для разделения абзацев.
        var hasBlankLineSeparators = false;
        var seenContentBeforeBlank = false;
        var seenBlankAfterContent = false;
        foreach (var line in rawLines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                if (seenContentBeforeBlank)
                {
                    seenBlankAfterContent = true;
                }
            }
            else
            {
                if (seenBlankAfterContent)
                {
                    hasBlankLineSeparators = true;
                    break;
                }

                seenContentBeforeBlank = true;
            }
        }

        var blocks = new List<BookBlock>();

        if (hasBlankLineSeparators)
        {
            var paragraphBuilder = new StringBuilder();
            foreach (var line in rawLines)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    FlushParagraph(paragraphBuilder, blocks);
                }
                else
                {
                    var trimmed = Fb2BookLoader.NormalizeWhitespace(line);
                    if (trimmed.Length > 0)
                    {
                        if (paragraphBuilder.Length > 0)
                        {
                            paragraphBuilder.Append(' ');
                        }

                        paragraphBuilder.Append(trimmed);
                    }
                }
            }

            FlushParagraph(paragraphBuilder, blocks);
        }
        else
        {
            foreach (var line in rawLines)
            {
                var trimmed = Fb2BookLoader.NormalizeWhitespace(line);
                if (trimmed.Length > 0)
                {
                    blocks.Add(new BookBlock(blocks.Count, ChapterId: null, BookBlockKind.Paragraph, trimmed));
                }
            }
        }

        return blocks;
    }

    private static void FlushParagraph(StringBuilder paragraphBuilder, List<BookBlock> blocks)
    {
        if (paragraphBuilder.Length == 0)
        {
            return;
        }

        var text = paragraphBuilder.ToString().Trim();
        paragraphBuilder.Clear();

        if (text.Length > 0)
        {
            blocks.Add(new BookBlock(blocks.Count, ChapterId: null, BookBlockKind.Paragraph, text));
        }
    }
}
