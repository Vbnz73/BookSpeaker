namespace BookSpeaker.Core.Models;

/// <summary>
/// Сохранённая позиция чтения конкретной книги.
/// </summary>
public sealed class ReadingPosition
{
    public string SourcePath { get; set; } = string.Empty;
    public string? ArchiveEntryName { get; set; }
    public string? SourceEncodingName { get; set; }
    public string? BookTitle { get; set; }
    public int BlockIndex { get; set; }
    public int TotalBlocks { get; set; }
    public string? BlockTextHash { get; set; }
    public BookFileFingerprint? FileFingerprint { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
