namespace BookSpeaker.Core.Models;

/// <summary>
/// Раздел или глава книги с привязкой к первому текстовому блоку.
/// </summary>
public sealed record BookChapter(
    string Id,
    string Title,
    int StartBlockIndex,
    int Level = 0);
