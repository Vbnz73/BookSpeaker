using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using BookSpeaker.Core.Formats;
using BookSpeaker.Core.Models;

namespace BookSpeaker.Formats.Loaders;

/// <summary>
/// Преобразует Markdown (.md) в читаемые абзацы для движка озвучивания.
/// Оформление удаляется, текст ссылок, списков и блоков кода сохраняется.
/// </summary>
public sealed class MarkdownBookLoader : IBookFormatLoader
{
    public const long MaxMarkdownFileSizeBytes = 100L * 1024 * 1024;

    public bool CanLoad(string filePath) =>
        !string.IsNullOrWhiteSpace(filePath)
        && filePath.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

    public async Task<BookLoadResult> LoadAsync(
        string filePath,
        BookLoadOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!File.Exists(filePath))
            throw new FileNotFoundException("Markdown-файл не найден.", filePath);

        var info = new FileInfo(filePath);
        if (info.Length > MaxMarkdownFileSizeBytes)
            throw new BookFormatException($"Размер Markdown-файла превышает допустимый лимит ({MaxMarkdownFileSizeBytes / (1024 * 1024)} МБ).");

        var bytes = await File.ReadAllBytesAsync(filePath, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        string markdown;
        try
        {
            var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            markdown = new UTF8Encoding(false, true).GetString(bytes, offset, bytes.Length - offset);
        }
        catch (DecoderFallbackException ex)
        {
            throw new BookFormatException("Markdown-файл должен быть сохранён в кодировке UTF-8.", ex);
        }

        var fingerprint = await BookFileFingerprint.FromFileAsync(filePath, cancellationToken).ConfigureAwait(false);
        var blocks = ConvertToBlocks(markdown);
        if (blocks.Count == 0)
            throw new BookFormatException("Markdown-файл не содержит текста для чтения.");

        var document = new BookDocument
        {
            Id = Fb2BookLoader.ComputeDocumentId(filePath, archiveEntryName: null, fingerprint),
            SourcePath = filePath,
            Title = Path.GetFileNameWithoutExtension(filePath),
            Authors = Array.Empty<string>(),
            Chapters = Array.Empty<BookChapter>(),
            Blocks = blocks,
            NotesBlocks = Array.Empty<BookBlock>(),
            ArchiveEntryName = null,
            SourceEncodingName = "utf-8",
            Fingerprint = fingerprint
        };

        return BookLoadResult.Success(document);
    }

    private static IReadOnlyList<BookBlock> ConvertToBlocks(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var blocks = new List<BookBlock>();
        var paragraph = new StringBuilder();
        var code = new StringBuilder();
        var inCodeFence = false;
        var fenceMarker = string.Empty;
        var inFrontMatter = lines.Length > 0 && lines[0].Trim() == "---";
        var frontMatterOpening = inFrontMatter;

        void FlushParagraph()
        {
            var value = paragraph.ToString().Trim();
            paragraph.Clear();
            if (value.Length > 0)
                blocks.Add(new BookBlock(blocks.Count, ChapterId: null, BookBlockKind.Paragraph, value));
        }

        void FlushCode()
        {
            var value = code.ToString().TrimEnd();
            code.Clear();
            if (value.Length > 0)
                blocks.Add(new BookBlock(blocks.Count, ChapterId: null, BookBlockKind.Paragraph, value));
        }

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();

            if (inFrontMatter)
            {
                if (trimmed == "---")
                {
                    if (frontMatterOpening)
                        frontMatterOpening = false;
                    else
                        inFrontMatter = false;
                }
                continue;
            }

            if (inCodeFence)
            {
                if (trimmed.StartsWith(fenceMarker, StringComparison.Ordinal))
                {
                    inCodeFence = false;
                    FlushCode();
                }
                else
                {
                    if (code.Length > 0) code.AppendLine();
                    code.Append(rawLine);
                }
                continue;
            }

            if (trimmed.StartsWith(new string((char)96, 3), StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                FlushParagraph();
                fenceMarker = trimmed.StartsWith("~~~", StringComparison.Ordinal) ? "~~~" : new string((char)96, 3);
                inCodeFence = true;
                continue;
            }

            if (string.IsNullOrWhiteSpace(trimmed))
            {
                FlushParagraph();
                continue;
            }

            if (Regex.IsMatch(trimmed, @"^(---+|\*\*\*+|___+)$"))
            {
                FlushParagraph();
                continue;
            }

            var isHeading = Regex.IsMatch(trimmed, @"^#{1,6}\s+");
            var isListItem = Regex.IsMatch(rawLine, @"^\s*(?:[-+*]|\d+[.)])\s+");
            var isQuote = trimmed.StartsWith(">", StringComparison.Ordinal);
            if (isHeading || isListItem || isQuote)
                FlushParagraph();

            var text = rawLine.Trim();
            text = Regex.Replace(text, @"^#{1,6}\s+", string.Empty);
            text = Regex.Replace(text, @"^\s*(?:[-+*]|\d+[.)])\s+", string.Empty);
            text = Regex.Replace(text, @"^\s*>\s?", string.Empty);
            text = Regex.Replace(text, @"!\[([^\]]*)\]\([^)]+\)", "$1");
            text = Regex.Replace(text, @"\[([^\]]+)\]\([^)]+\)", "$1");
            text = Regex.Replace(text, @"\[([^\]]+)\]\[[^\]]*\]", "$1");
            text = Regex.Replace(text, @"\[\^[^\]]+\]", string.Empty);
            text = Regex.Replace(text, @"<!--.*?-->", string.Empty);
            text = Regex.Replace(text, @"</?[A-Za-z][^>]*>", string.Empty);
            text = Regex.Replace(text, @"\\([\\*_{}\[\]()#+.!>~-])", "$1");
            text = Regex.Replace(text, @"\*\*|__|~~|\x60|(?<!\w)[*_]|[*_](?!\w)", string.Empty);
            text = WebUtility.HtmlDecode(text).Trim();

            if (text.Length == 0)
            {
                if (isHeading || isListItem || isQuote) FlushParagraph();
                continue;
            }

            if (paragraph.Length > 0)
                paragraph.Append(' ');
            paragraph.Append(text);

            if (isHeading || isListItem || isQuote)
                FlushParagraph();
        }

        if (inCodeFence)
            FlushCode();
        FlushParagraph();
        return blocks;
    }
}
