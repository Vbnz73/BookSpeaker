using BookSpeaker.Core.Text;
using Xunit;

namespace BookSpeaker.Core.Tests;

public sealed class TextChunkerTests
{
    [Fact]
    public void SplitBlock_ShortText_ReturnsSingleChunkBoundToBlock()
    {
        var chunks = TextChunker.SplitBlock(5, "Короткий абзац текста.", maxChunkLength: 100);

        Assert.Single(chunks);
        Assert.Equal(5, chunks[0].BlockIndex);
        Assert.Equal(0, chunks[0].ChunkIndex);
        Assert.Equal(1, chunks[0].TotalChunksInBlock);
        Assert.Equal("Короткий абзац текста.", chunks[0].Text);
    }

    [Fact]
    public void SplitBlock_WhitespaceOnly_ReturnsEmpty()
    {
        var chunks = TextChunker.SplitBlock(0, "   \r\n\t  ", maxChunkLength: 100);
        Assert.Empty(chunks);
    }

    [Fact]
    public void SplitBlock_LongText_SplitsPreferringSentenceBoundaries()
    {
        var text = "Первое предложение довольно длинное для проверки. " +
                   "Второе предложение тоже достаточно длинное. " +
                   "Третье предложение завершает этот абзац.";

        var chunks = TextChunker.SplitBlock(3, text, maxChunkLength: 60);

        Assert.True(chunks.Count >= 3);
        Assert.All(chunks, c =>
        {
            Assert.Equal(3, c.BlockIndex);
            Assert.Equal(chunks.Count, c.TotalChunksInBlock);
            Assert.True(c.Text.Length <= 60);
        });
        Assert.EndsWith(".", chunks[0].Text);
        Assert.EndsWith(".", chunks[1].Text);
    }

    [Fact]
    public void SplitBlock_VeryLongSingleWord_HardSplitsWithoutInfiniteLoop()
    {
        var word = new string('а', 150);

        var chunks = TextChunker.SplitBlock(2, word, maxChunkLength: 40);

        Assert.Equal(4, chunks.Count);
        Assert.Equal(150, chunks.Sum(c => c.Text.Length));
        Assert.All(chunks, c => Assert.True(c.Text.Length <= 40));
    }
}
