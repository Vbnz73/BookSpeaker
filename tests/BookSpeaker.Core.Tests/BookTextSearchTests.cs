using BookSpeaker.Core.Models;
using BookSpeaker.Core.Text;
using Xunit;

namespace BookSpeaker.Core.Tests;

public sealed class BookTextSearchTests
{
    [Fact]
    public void Find_IsCaseInsensitiveAndReturnsAllMatchesInBookOrder()
    {
        var document = CreateDocument("Всё хорошо. Всё получится.", "И снова ВСЁ хорошо.");
        var matches = BookTextSearch.Find(document, "всё");
        Assert.Equal(3, matches.Count);
        Assert.Equal(new BookTextSearchMatch(0, 0, 3), matches[0]);
        Assert.Equal(new BookTextSearchMatch(0, 12, 3), matches[1]);
        Assert.Equal(new BookTextSearchMatch(1, 8, 3), matches[2]);
    }

    [Fact]
    public void Find_DoesNotMatchAcrossBlockBoundaries()
    {
        var document = CreateDocument("книга", "speaker");
        Assert.Empty(BookTextSearch.Find(document, "книга speaker"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Find_ReturnsEmptyForBlankQuery(string? query)
    {
        var document = CreateDocument("Текст книги.");
        Assert.Empty(BookTextSearch.Find(document, query!));
    }

    [Fact]
    public void FindNextAndPrevious_WrapAroundResults()
    {
        var matches = new[]
        {
            new BookTextSearchMatch(0, 2, 3),
            new BookTextSearchMatch(1, 4, 3),
            new BookTextSearchMatch(2, 6, 3)
        };
        Assert.Equal(matches[0], BookTextSearch.FindNext(matches, -1));
        Assert.Equal(matches[2], BookTextSearch.FindPrevious(matches, -1));
        Assert.Equal(matches[0], BookTextSearch.FindNext(matches, 2));
        Assert.Equal(matches[2], BookTextSearch.FindPrevious(matches, 0));
    }

    [Fact]
    public void FindNextAndPrevious_ReturnNullWhenThereAreNoResults()
    {
        Assert.Null(BookTextSearch.FindNext(Array.Empty<BookTextSearchMatch>(), -1));
        Assert.Null(BookTextSearch.FindPrevious(Array.Empty<BookTextSearchMatch>(), -1));
    }

    private static BookDocument CreateDocument(params string[] paragraphs) => new()
    {
        Id = "search-test",
        SourcePath = @"C:\Books\search-test.txt",
        Title = "Тест поиска",
        Blocks = paragraphs.Select((text, index) =>
            new BookBlock(index, null, BookBlockKind.Paragraph, text)).ToArray()
    };
}

