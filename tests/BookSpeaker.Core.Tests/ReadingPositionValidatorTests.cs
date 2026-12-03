using BookSpeaker.Core.Models;
using BookSpeaker.Core.Services;
using Xunit;

namespace BookSpeaker.Core.Tests;

public sealed class ReadingPositionValidatorTests
{
    private static BookDocument CreateSampleDocument(string hash, params string[] paragraphs)
    {
        var blocks = paragraphs
            .Select((text, index) => new BookBlock(index, null, BookBlockKind.Paragraph, text))
            .ToList();

        return new BookDocument
        {
            Id = "doc-1",
            SourcePath = @"C:\Books\sample.fb2",
            Title = "Тестовая книга",
            Blocks = blocks,
            Fingerprint = new BookFileFingerprint(1024, DateTime.UtcNow, hash)
        };
    }

    [Fact]
    public void Validate_WhenFileUnchanged_ReturnsExactSavedBlockWithoutWarning()
    {
        var doc = CreateSampleDocument("HASH_A", "Абзац 1", "Абзац 2", "Абзац 3");
        var saved = ReadingPositionValidator.CreatePosition(doc, 1);

        var result = ReadingPositionValidator.Validate(doc, saved);

        Assert.Equal(PositionValidationStatus.Valid, result.Status);
        Assert.Equal(1, result.ResolvedBlockIndex);
        Assert.Null(result.WarningMessage);
    }

    [Fact]
    public void Validate_WhenFileModifiedAndBlockShifted_FindsMatchingBlockWithWarning()
    {
        var originalDoc = CreateSampleDocument("HASH_A", "Абзац 1", "Уникальный абзац 2", "Абзац 3");
        var saved = ReadingPositionValidator.CreatePosition(originalDoc, 1);

        var modifiedDoc = CreateSampleDocument("HASH_B", "Новое предисловие", "Абзац 1", "Уникальный абзац 2", "Абзац 3");

        var result = ReadingPositionValidator.Validate(modifiedDoc, saved);

        Assert.Equal(PositionValidationStatus.FileModifiedPositionMatched, result.Status);
        Assert.Equal(2, result.ResolvedBlockIndex);
        Assert.NotNull(result.WarningMessage);
    }

    [Fact]
    public void Validate_WhenFileShortenedAndIndexOutOfRange_ResetsToStartWithWarning()
    {
        var originalDoc = CreateSampleDocument("HASH_A", "А1", "А2", "А3", "А4", "А5");
        var saved = ReadingPositionValidator.CreatePosition(originalDoc, 4);

        var shortenedDoc = CreateSampleDocument("HASH_B", "Совсем другой текст");

        var result = ReadingPositionValidator.Validate(shortenedDoc, saved);

        Assert.Equal(PositionValidationStatus.FileModifiedResetToStart, result.Status);
        Assert.Equal(0, result.ResolvedBlockIndex);
        Assert.NotNull(result.WarningMessage);
    }

    [Fact]
    public void CalculateTextPositionPercent_ReflectsPositionWithoutExceedingBounds()
    {
        var doc = CreateSampleDocument("HASH_A", "12345", "12345", "12345", "12345");

        Assert.Equal(25.0, doc.CalculateTextPositionPercent(0));
        Assert.Equal(50.0, doc.CalculateTextPositionPercent(1));
        Assert.Equal(75.0, doc.CalculateTextPositionPercent(2));
        Assert.Equal(100.0, doc.CalculateTextPositionPercent(3));
    }
}
