namespace BookSpeaker.Core.Models;

/// <summary>
/// Основная единица отображения и озвучивания текста (обычно абзац или заголовок).
/// Поле <see cref="Id"/> сохраняет стабильный порядок блоков в документе (0-based).
/// </summary>
public sealed record BookBlock(
    int Id,
    string? ChapterId,
    BookBlockKind Kind,
    string Text,
    MarkdownPresentation? Presentation = null);
