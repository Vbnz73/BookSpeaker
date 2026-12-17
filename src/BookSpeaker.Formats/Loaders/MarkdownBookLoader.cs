using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using BookSpeaker.Core.Formats;
using BookSpeaker.Core.Models;

namespace BookSpeaker.Formats.Loaders;

/// <summary>
/// Разбирает распространённый Markdown в блоки с чистым текстом для TTS
/// и отдельными данными оформления для визуального чтения.
/// </summary>
public sealed class MarkdownBookLoader : IBookFormatLoader
{
    public const long MaxMarkdownFileSizeBytes = 100L * 1024 * 1024;

    private static readonly Regex InlineTokenRegex = new(
        @"(?<bold>\*\*(?<boldText>.+?)\*\*|__(?<boldText2>.+?)__)|(?<strike>~~(?<strikeText>.+?)~~)|(?<code>`(?<codeText>[^`]+)`)|(?<link>\[(?<linkText>[^\]]+)\]\((?<url>[^)]+)\))|(?<italic>\*(?<italicText>[^*]+?)\*|_(?<italicText2>[^_]+?)_)",
        RegexOptions.Compiled);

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

        void AddBlock(string rawText, MarkdownBlockStyle style, int headingLevel = 0, int listNumber = 0)
        {
            var presentation = CreatePresentation(rawText.Trim(), style, headingLevel, listNumber);
            var plainText = string.Concat(presentation.Spans?.Select(span => span.Text) ?? Array.Empty<string>());
            if (plainText.Length == 0)
                return;
            blocks.Add(new BookBlock(blocks.Count, null, style == MarkdownBlockStyle.Heading
                ? headingLevel <= 1 ? BookBlockKind.ChapterHeading : BookBlockKind.SectionHeading
                : style == MarkdownBlockStyle.Quote ? BookBlockKind.Epigraph : BookBlockKind.Paragraph,
                plainText,
                presentation));
        }

        void FlushParagraph()
        {
            var value = paragraph.ToString().Trim();
            paragraph.Clear();
            if (value.Length > 0)
                AddBlock(value, MarkdownBlockStyle.Paragraph);
        }

        void FlushCode()
        {
            var value = code.ToString().TrimEnd();
            code.Clear();
            if (value.Length > 0)
                AddBlock(value, MarkdownBlockStyle.Code);
        }

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();

            if (inFrontMatter)
            {
                if (trimmed == "---")
                {
                    if (frontMatterOpening) frontMatterOpening = false;
                    else inFrontMatter = false;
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

            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                FlushParagraph();
                fenceMarker = trimmed.StartsWith("~~~", StringComparison.Ordinal) ? "~~~" : "```";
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

            var heading = Regex.Match(trimmed, @"^(#{1,6})\s+(.+)$");
            if (heading.Success)
            {
                FlushParagraph();
                AddBlock(heading.Groups[2].Value, MarkdownBlockStyle.Heading, heading.Groups[1].Length);
                continue;
            }

            var list = Regex.Match(rawLine, @"^\s*(?<marker>[-+*]|(?<number>\d+)[.)])\s+(?<text>.+)$");
            if (list.Success)
            {
                FlushParagraph();
                var ordered = list.Groups["number"].Success;
                var number = ordered && int.TryParse(list.Groups["number"].Value, out var parsed) ? parsed : 0;
                AddBlock(list.Groups["text"].Value, ordered ? MarkdownBlockStyle.OrderedListItem : MarkdownBlockStyle.UnorderedListItem, listNumber: number);
                continue;
            }

            if (trimmed.StartsWith(">", StringComparison.Ordinal))
            {
                FlushParagraph();
                AddBlock(Regex.Replace(trimmed, @"^>\s?", string.Empty), MarkdownBlockStyle.Quote);
                continue;
            }

            paragraph.Append(paragraph.Length > 0 ? " " : string.Empty);
            paragraph.Append(rawLine.Trim());
        }

        if (inCodeFence) FlushCode();
        FlushParagraph();
        return blocks;
    }

    private static MarkdownPresentation CreatePresentation(
        string rawText,
        MarkdownBlockStyle style,
        int headingLevel = 0,
        int listNumber = 0)
    {
        if (style == MarkdownBlockStyle.Code)
            return new MarkdownPresentation(style, headingLevel, listNumber, new[] { new MarkdownInlineSpan(rawText, IsCode: true) });

        if (style == MarkdownBlockStyle.Code)
            return new MarkdownPresentation(style, headingLevel, listNumber, new[] { new MarkdownInlineSpan(rawText, IsCode: true) });

        var text = Regex.Replace(rawText, @"!\[([^\]]*)\]\([^)]+\)", "$1");
        text = Regex.Replace(text, @"\[\^([^\]]+)\]", string.Empty);
        text = Regex.Replace(text, @"<!--.*?-->", string.Empty);
        text = Regex.Replace(text, @"</?[A-Za-z][^>]*>", string.Empty);
        text = Regex.Replace(text, @"\\([\\*_{}\[\]()#+.!>~-])", "$1");
        text = WebUtility.HtmlDecode(text);

        var spans = new List<MarkdownInlineSpan>();
        var cursor = 0;
        foreach (Match match in InlineTokenRegex.Matches(text))
        {
            if (match.Index > cursor)
                spans.Add(new MarkdownInlineSpan(text[cursor..match.Index]));

            if (match.Groups["bold"].Success)
                spans.Add(new MarkdownInlineSpan(match.Groups["boldText"].Success ? match.Groups["boldText"].Value : match.Groups["boldText2"].Value, IsBold: true));
            else if (match.Groups["strike"].Success)
                spans.Add(new MarkdownInlineSpan(match.Groups["strikeText"].Value));
            else if (match.Groups["code"].Success)
                spans.Add(new MarkdownInlineSpan(match.Groups["codeText"].Value, IsCode: true));
            else if (match.Groups["link"].Success)
                spans.Add(new MarkdownInlineSpan(match.Groups["linkText"].Value, LinkUrl: match.Groups["url"].Value));
            else if (match.Groups["italic"].Success)
                spans.Add(new MarkdownInlineSpan(match.Groups["italicText"].Success ? match.Groups["italicText"].Value : match.Groups["italicText2"].Value, IsItalic: true));

            cursor = match.Index + match.Length;
        }

        if (cursor < text.Length)
            spans.Add(new MarkdownInlineSpan(text[cursor..]));

        if (spans.Count == 0 && text.Length > 0)
            spans.Add(new MarkdownInlineSpan(text));

        return new MarkdownPresentation(style, headingLevel, listNumber, spans);
    }
}
