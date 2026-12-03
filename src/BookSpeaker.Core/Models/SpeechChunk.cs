namespace BookSpeaker.Core.Models;

/// <summary>
/// Ограниченный по длине речевой фрагмент, привязанный к исходному текстовому блоку (абзацу).
/// </summary>
public sealed record SpeechChunk(
    int BlockIndex,
    int ChunkIndex,
    int TotalChunksInBlock,
    string Text);
