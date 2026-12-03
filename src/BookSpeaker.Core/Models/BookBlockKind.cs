namespace BookSpeaker.Core.Models;

/// <summary>
/// Тип текстового блока книги.
/// </summary>
public enum BookBlockKind
{
    Title,
    ChapterHeading,
    SectionHeading,
    Subtitle,
    Paragraph,
    Epigraph,
    PoemLine,
    Citation,
    Note
}
