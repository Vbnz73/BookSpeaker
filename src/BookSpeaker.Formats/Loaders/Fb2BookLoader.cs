using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using BookSpeaker.Core.Formats;
using BookSpeaker.Core.Models;
using BookSpeaker.Formats.Security;

namespace BookSpeaker.Formats.Loaders;

/// <summary>
/// Загрузчик книг в формате FictionBook 2 (.fb2).
/// </summary>
public sealed class Fb2BookLoader : IBookFormatLoader
{
    public bool CanLoad(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        return filePath.EndsWith(".fb2", StringComparison.OrdinalIgnoreCase);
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
            throw new FileNotFoundException("Файл книги не найден.", filePath);
        }

        var fingerprint = await BookFileFingerprint.FromFileAsync(filePath, cancellationToken).ConfigureAwait(false);

        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 81920,
            useAsync: true);

        var document = await ParseStreamAsync(
            stream,
            filePath,
            archiveEntryName: null,
            fingerprint,
            cancellationToken).ConfigureAwait(false);

        return BookLoadResult.Success(document);
    }

    internal async Task<BookDocument> ParseStreamAsync(
        Stream stream,
        string sourcePath,
        string? archiveEntryName,
        BookFileFingerprint? fingerprint,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        EncodingRegistration.EnsureRegistered();

        XDocument xDoc;
        try
        {
            using var reader = SafeXmlReaderFactory.Create(stream);
            xDoc = await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (BookFormatException)
        {
            throw;
        }
        catch (XmlException ex)
        {
            var isDtdError = ex.Message.Contains("DTD", StringComparison.OrdinalIgnoreCase);
            var message = isDtdError
                ? "Файл FB2 отклонён из соображений безопасности: обнаружено объявление DTD или внешних XML-сущностей."
                : $"Не удалось разобрать XML-структуру файла FB2: {ex.Message}";
            throw new BookFormatException(message, ex);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            throw new BookFormatException($"Ошибка при чтении файла FB2: {ex.Message}", ex);
        }

        var root = xDoc.Root;
        if (root is null || !string.Equals(root.Name.LocalName, "FictionBook", StringComparison.OrdinalIgnoreCase))
        {
            throw new BookFormatException("Файл не является корректным документом FictionBook (отсутствует корневой элемент FictionBook).");
        }

        var ns = root.Name.Namespace;
        var (title, authors) = ExtractMetadata(root, ns, sourcePath, archiveEntryName);

        var mainBlocks = new List<BookBlock>();
        var notesBlocks = new List<BookBlock>();
        var chapters = new List<BookChapter>();
        var chapterCounter = 0;

        foreach (var body in root.Elements(ns + "body"))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var bodyName = body.Attribute("name")?.Value?.Trim();
            var isNotesBody = string.Equals(bodyName, "notes", StringComparison.OrdinalIgnoreCase)
                || string.Equals(bodyName, "comments", StringComparison.OrdinalIgnoreCase);

            if (isNotesBody)
            {
                ExtractBodyElements(
                    body,
                    ns,
                    notesBlocks,
                    chapters: null,
                    ref chapterCounter,
                    currentChapterId: "notes",
                    sectionLevel: 0,
                    forceKind: BookBlockKind.Note,
                    cancellationToken);
            }
            else
            {
                ExtractBodyElements(
                    body,
                    ns,
                    mainBlocks,
                    chapters,
                    ref chapterCounter,
                    currentChapterId: null,
                    sectionLevel: 0,
                    forceKind: null,
                    cancellationToken);
            }
        }

        if (mainBlocks.Count == 0)
        {
            throw new BookFormatException("В файле FB2 не найден основной текст книги.");
        }

        var docId = ComputeDocumentId(sourcePath, archiveEntryName, fingerprint);
        var encodingName = xDoc.Declaration?.Encoding ?? "utf-8";

        return new BookDocument
        {
            Id = docId,
            SourcePath = sourcePath,
            Title = title,
            Authors = authors,
            Chapters = chapters,
            Blocks = mainBlocks,
            NotesBlocks = notesBlocks,
            ArchiveEntryName = archiveEntryName,
            SourceEncodingName = encodingName,
            Fingerprint = fingerprint
        };
    }

    private static (string Title, IReadOnlyList<string> Authors) ExtractMetadata(
        XElement root,
        XNamespace ns,
        string sourcePath,
        string? archiveEntryName)
    {
        var titleInfo = root.Element(ns + "description")?.Element(ns + "title-info");

        var rawTitle = titleInfo?.Element(ns + "book-title") is XElement titleElement
            ? NormalizeWhitespace(ExtractInlineText(titleElement))
            : string.Empty;

        var title = string.IsNullOrWhiteSpace(rawTitle)
            ? GetFallbackTitle(sourcePath, archiveEntryName)
            : rawTitle;

        var authors = new List<string>();
        if (titleInfo is not null)
        {
            foreach (var authorElement in titleInfo.Elements(ns + "author"))
            {
                var parts = new[]
                {
                    NormalizeWhitespace(authorElement.Element(ns + "first-name")?.Value),
                    NormalizeWhitespace(authorElement.Element(ns + "middle-name")?.Value),
                    NormalizeWhitespace(authorElement.Element(ns + "last-name")?.Value)
                }.Where(p => !string.IsNullOrEmpty(p)).ToList();

                var fullName = parts.Count > 0
                    ? string.Join(" ", parts)
                    : NormalizeWhitespace(authorElement.Element(ns + "nickname")?.Value);

                if (!string.IsNullOrWhiteSpace(fullName))
                {
                    authors.Add(fullName);
                }
            }
        }

        return (title, authors);
    }

    private static void ExtractBodyElements(
        XElement container,
        XNamespace ns,
        List<BookBlock> targetBlocks,
        List<BookChapter>? chapters,
        ref int chapterCounter,
        string? currentChapterId,
        int sectionLevel,
        BookBlockKind? forceKind,
        CancellationToken cancellationToken)
    {
        foreach (var child in container.Elements())
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (child.Name.Namespace != ns)
            {
                continue;
            }

            switch (child.Name.LocalName)
            {
                case "title":
                {
                    var headingKind = forceKind ?? (sectionLevel == 0
                        ? BookBlockKind.Title
                        : sectionLevel == 1
                            ? BookBlockKind.ChapterHeading
                            : BookBlockKind.SectionHeading);
                    ExtractTitleElement(child, ns, targetBlocks, currentChapterId, headingKind);
                    break;
                }

                case "subtitle":
                    AddBlockIfNotEmpty(targetBlocks, currentChapterId, forceKind ?? BookBlockKind.Subtitle, ExtractInlineText(child));
                    break;

                case "p":
                    AddBlockIfNotEmpty(targetBlocks, currentChapterId, forceKind ?? BookBlockKind.Paragraph, ExtractInlineText(child));
                    break;

                case "epigraph":
                    ExtractEpigraph(child, ns, targetBlocks, currentChapterId, forceKind);
                    break;

                case "poem":
                    ExtractPoem(child, ns, targetBlocks, currentChapterId, forceKind);
                    break;

                case "cite":
                    ExtractCite(child, ns, targetBlocks, currentChapterId, forceKind);
                    break;

                case "table":
                    ExtractTable(child, ns, targetBlocks, currentChapterId, forceKind);
                    break;

                case "section":
                    ExtractSection(child, ns, targetBlocks, chapters, ref chapterCounter, currentChapterId, sectionLevel + 1, forceKind, cancellationToken);
                    break;

                case "annotation":
                    // Аннотация внутри тела (если встречается) обрабатывается как абзацы.
                    ExtractBodyElements(child, ns, targetBlocks, chapters, ref chapterCounter, currentChapterId, sectionLevel, forceKind, cancellationToken);
                    break;

                case "image":
                case "empty-line":
                    // Изображения и пустые разделители не озвучиваются.
                    break;
            }
        }
    }

    private static void ExtractSection(
        XElement section,
        XNamespace ns,
        List<BookBlock> targetBlocks,
        List<BookChapter>? chapters,
        ref int chapterCounter,
        string? parentChapterId,
        int sectionLevel,
        BookBlockKind? forceKind,
        CancellationToken cancellationToken)
    {
        var chapterId = parentChapterId;
        var titleElement = section.Element(ns + "title");
        var chapterTitle = titleElement is not null ? ExtractCombinedTitleText(titleElement, ns) : string.Empty;
        var startIndex = targetBlocks.Count;

        if (chapters is not null && !string.IsNullOrWhiteSpace(chapterTitle))
        {
            chapterCounter++;
            chapterId = section.Attribute("id")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(chapterId))
            {
                chapterId = $"ch-{chapterCounter}";
            }

            chapters.Add(new BookChapter(chapterId, chapterTitle, startIndex, Math.Max(0, sectionLevel - 1)));
        }

        ExtractBodyElements(
            section,
            ns,
            targetBlocks,
            chapters,
            ref chapterCounter,
            chapterId,
            sectionLevel,
            forceKind,
            cancellationToken);
    }

    private static void ExtractTitleElement(
        XElement titleElement,
        XNamespace ns,
        List<BookBlock> targetBlocks,
        string? chapterId,
        BookBlockKind kind)
    {
        var hasStructuredChildren = false;
        foreach (var child in titleElement.Elements())
        {
            if (child.Name == ns + "p")
            {
                hasStructuredChildren = true;
                AddBlockIfNotEmpty(targetBlocks, chapterId, kind, ExtractInlineText(child));
            }
        }

        if (!hasStructuredChildren)
        {
            AddBlockIfNotEmpty(targetBlocks, chapterId, kind, ExtractInlineText(titleElement));
        }
    }

    private static string ExtractCombinedTitleText(XElement titleElement, XNamespace ns)
    {
        var parts = titleElement.Elements(ns + "p")
            .Select(p => NormalizeWhitespace(ExtractInlineText(p)))
            .Where(t => !string.IsNullOrEmpty(t))
            .ToList();

        if (parts.Count > 0)
        {
            return string.Join(" — ", parts);
        }

        return NormalizeWhitespace(ExtractInlineText(titleElement));
    }

    private static void ExtractEpigraph(
        XElement epigraph,
        XNamespace ns,
        List<BookBlock> targetBlocks,
        string? chapterId,
        BookBlockKind? forceKind)
    {
        foreach (var child in epigraph.Elements())
        {
            if (child.Name.Namespace != ns)
            {
                continue;
            }

            switch (child.Name.LocalName)
            {
                case "p":
                case "text-author":
                    AddBlockIfNotEmpty(targetBlocks, chapterId, forceKind ?? BookBlockKind.Epigraph, ExtractInlineText(child));
                    break;
                case "poem":
                    ExtractPoem(child, ns, targetBlocks, chapterId, forceKind);
                    break;
                case "cite":
                    ExtractCite(child, ns, targetBlocks, chapterId, forceKind);
                    break;
            }
        }
    }

    private static void ExtractPoem(
        XElement poem,
        XNamespace ns,
        List<BookBlock> targetBlocks,
        string? chapterId,
        BookBlockKind? forceKind)
    {
        foreach (var child in poem.Elements())
        {
            if (child.Name.Namespace != ns)
            {
                continue;
            }

            switch (child.Name.LocalName)
            {
                case "title":
                    ExtractTitleElement(child, ns, targetBlocks, chapterId, forceKind ?? BookBlockKind.Subtitle);
                    break;
                case "epigraph":
                    ExtractEpigraph(child, ns, targetBlocks, chapterId, forceKind);
                    break;
                case "subtitle":
                    AddBlockIfNotEmpty(targetBlocks, chapterId, forceKind ?? BookBlockKind.Subtitle, ExtractInlineText(child));
                    break;
                case "stanza":
                    foreach (var stanzaChild in child.Elements())
                    {
                        if (stanzaChild.Name.Namespace != ns)
                        {
                            continue;
                        }

                        switch (stanzaChild.Name.LocalName)
                        {
                            case "title":
                                ExtractTitleElement(stanzaChild, ns, targetBlocks, chapterId, forceKind ?? BookBlockKind.Subtitle);
                                break;
                            case "subtitle":
                                AddBlockIfNotEmpty(targetBlocks, chapterId, forceKind ?? BookBlockKind.Subtitle, ExtractInlineText(stanzaChild));
                                break;
                            case "v":
                                AddBlockIfNotEmpty(targetBlocks, chapterId, forceKind ?? BookBlockKind.PoemLine, ExtractInlineText(stanzaChild));
                                break;
                        }
                    }
                    break;
                case "text-author":
                case "date":
                    AddBlockIfNotEmpty(targetBlocks, chapterId, forceKind ?? BookBlockKind.Epigraph, ExtractInlineText(child));
                    break;
            }
        }
    }

    private static void ExtractCite(
        XElement cite,
        XNamespace ns,
        List<BookBlock> targetBlocks,
        string? chapterId,
        BookBlockKind? forceKind)
    {
        foreach (var child in cite.Elements())
        {
            if (child.Name.Namespace != ns)
            {
                continue;
            }

            switch (child.Name.LocalName)
            {
                case "p":
                case "text-author":
                    AddBlockIfNotEmpty(targetBlocks, chapterId, forceKind ?? BookBlockKind.Citation, ExtractInlineText(child));
                    break;
                case "subtitle":
                    AddBlockIfNotEmpty(targetBlocks, chapterId, forceKind ?? BookBlockKind.Subtitle, ExtractInlineText(child));
                    break;
                case "poem":
                    ExtractPoem(child, ns, targetBlocks, chapterId, forceKind);
                    break;
                case "table":
                    ExtractTable(child, ns, targetBlocks, chapterId, forceKind);
                    break;
            }
        }
    }

    private static void ExtractTable(
        XElement table,
        XNamespace ns,
        List<BookBlock> targetBlocks,
        string? chapterId,
        BookBlockKind? forceKind)
    {
        foreach (var row in table.Elements(ns + "tr"))
        {
            var cells = row.Elements()
                .Where(c => c.Name == ns + "td" || c.Name == ns + "th")
                .Select(c => NormalizeWhitespace(ExtractInlineText(c)))
                .Where(t => !string.IsNullOrEmpty(t))
                .ToList();

            if (cells.Count > 0)
            {
                AddBlockIfNotEmpty(targetBlocks, chapterId, forceKind ?? BookBlockKind.Paragraph, string.Join(" — ", cells));
            }
        }
    }

    private static string ExtractInlineText(XElement element)
    {
        var sb = new StringBuilder();
        AppendInlineNodes(element, sb);
        return sb.ToString();
    }

    private static void AppendInlineNodes(XContainer container, StringBuilder sb)
    {
        foreach (var node in container.Nodes())
        {
            switch (node)
            {
                case XText textNode:
                    sb.Append(textNode.Value);
                    break;
                case XElement childElement:
                    if (string.Equals(childElement.Name.LocalName, "image", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    AppendInlineNodes(childElement, sb);
                    break;
            }
        }
    }

    private static void AddBlockIfNotEmpty(
        List<BookBlock> targetBlocks,
        string? chapterId,
        BookBlockKind kind,
        string rawText)
    {
        var text = NormalizeWhitespace(rawText);
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        targetBlocks.Add(new BookBlock(targetBlocks.Count, chapterId, kind, text));
    }

    internal static string NormalizeWhitespace(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(input.Length);
        var prevWhitespace = true;

        foreach (var ch in input)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!prevWhitespace)
                {
                    sb.Append(' ');
                    prevWhitespace = true;
                }
            }
            else
            {
                sb.Append(ch);
                prevWhitespace = false;
            }
        }

        if (sb.Length > 0 && sb[^1] == ' ')
        {
            sb.Length--;
        }

        return sb.ToString();
    }

    private static string GetFallbackTitle(string sourcePath, string? archiveEntryName)
    {
        var nameSource = !string.IsNullOrWhiteSpace(archiveEntryName) ? archiveEntryName : sourcePath;
        var fileName = Path.GetFileName(nameSource);
        if (fileName.EndsWith(".fb2.zip", StringComparison.OrdinalIgnoreCase))
        {
            return fileName[..^8];
        }

        return Path.GetFileNameWithoutExtension(fileName);
    }

    internal static string ComputeDocumentId(string sourcePath, string? archiveEntryName, BookFileFingerprint? fingerprint)
    {
        var key = $"{Path.GetFullPath(sourcePath)}|{archiveEntryName ?? string.Empty}|{fingerprint?.ContentSha256 ?? string.Empty}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(hash)[..16];
    }
}
