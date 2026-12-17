namespace BookSpeaker.Core.Models;

/// <summary>Семантическое оформление Markdown-блока, не влияющее на текст для озвучивания.</summary>
public enum MarkdownBlockStyle
{
    Paragraph,
    Heading,
    UnorderedListItem,
    OrderedListItem,
    Quote,
    Code
}

/// <summary>Фрагмент текста с inline-оформлением Markdown.</summary>
public sealed record MarkdownInlineSpan(
    string Text,
    bool IsBold = false,
    bool IsItalic = false,
    bool IsCode = false,
    string? LinkUrl = null);

/// <summary>Данные визуального оформления Markdown; Text в BookBlock остаётся чистым текстом для TTS.</summary>
public sealed record MarkdownPresentation(
    MarkdownBlockStyle Style,
    int HeadingLevel = 0,
    int ListNumber = 0,
    IReadOnlyList<MarkdownInlineSpan>? Spans = null);
