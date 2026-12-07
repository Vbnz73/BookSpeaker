namespace BookSpeaker.Core.Models;

public sealed record BookmarkResolution(
    int? BlockIndex,
    bool IsExact,
    string? Message)
{
    public bool IsResolved => BlockIndex.HasValue;
}
