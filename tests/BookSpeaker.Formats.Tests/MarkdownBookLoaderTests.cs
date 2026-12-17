using System.Text;
using BookSpeaker.Core.Formats;
using BookSpeaker.Formats.Loaders;
using Xunit;

namespace BookSpeaker.Formats.Tests;

public sealed class MarkdownBookLoaderTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"BookSpeakerMarkdownTests_{Guid.NewGuid():N}");
    private readonly MarkdownBookLoader _loader = new();

    public MarkdownBookLoaderTests() => Directory.CreateDirectory(_tempDir);

    [Fact]
    public void CanLoad_IsCaseInsensitiveAndOnlyMatchesMd()
    {
        Assert.True(_loader.CanLoad("book.md"));
        Assert.True(_loader.CanLoad("BOOK.MD"));
        Assert.False(_loader.CanLoad("book.txt"));
        Assert.False(_loader.CanLoad("book.epub"));
    }

    [Fact]
    public async Task LoadAsync_ConvertsCommonMarkdownToReadableParagraphs()
    {
        var path = Path.Combine(_tempDir, "sample.md");
        var ticks = ((char)96).ToString();
        var markdown = """
            ---
            title: Игнорируемые метаданные
            ---

            # Первая глава

            Это **важный** текст со [ссылкой](https://example.com) и кодом.

            - Первый пункт
            2. Второй пункт

            > Цитата автора.

            ~~~csharp
            var answer = 42;
            ~~~
            """.Replace("кодом", ticks + "кодом" + ticks);
        await File.WriteAllTextAsync(path, markdown, new UTF8Encoding(false));

        var result = await _loader.LoadAsync(path);

        Assert.Equal(BookLoadStatus.Success, result.Status);
        Assert.Equal("sample", result.Document!.Title);
        Assert.Equal("utf-8", result.Document.SourceEncodingName);
        Assert.Equal(
            new[]
            {
                "Первая глава",
                "Это важный текст со ссылкой и кодом.",
                "Первый пункт",
                "Второй пункт",
                "Цитата автора.",
                "var answer = 42;"
            },
            result.Document.Blocks.Select(block => block.Text));

        var blocks = result.Document.Blocks;
        Assert.Equal(BookSpeaker.Core.Models.MarkdownBlockStyle.Heading, blocks[0].Presentation!.Style);
        Assert.Equal(1, blocks[0].Presentation!.HeadingLevel);

        var paragraphBlock = blocks[1];
        Assert.Contains(paragraphBlock.Presentation!.Spans!, span => span.Text == "важный" && span.IsBold);
        Assert.Contains(paragraphBlock.Presentation!.Spans!, span => span.Text == "ссылкой" && span.LinkUrl == "https://example.com");
        Assert.DoesNotContain("*", paragraphBlock.Text);
        Assert.Equal(BookSpeaker.Core.Models.MarkdownBlockStyle.UnorderedListItem, blocks[2].Presentation!.Style);
        Assert.Equal(BookSpeaker.Core.Models.MarkdownBlockStyle.OrderedListItem, blocks[3].Presentation!.Style);
        Assert.Equal(BookSpeaker.Core.Models.MarkdownBlockStyle.Quote, blocks[4].Presentation!.Style);
        Assert.Equal(BookSpeaker.Core.Models.MarkdownBlockStyle.Code, blocks[5].Presentation!.Style);
    }

    [Fact]
    public async Task CompositeLoader_DefaultConfigurationSupportsMarkdown()
    {
        var path = Path.Combine(_tempDir, "integrated.md");
        await File.WriteAllTextAsync(path, "# Заголовок\n\nТекст книги.", new UTF8Encoding(false));
        var composite = CompositeBookLoader.CreateDefault();

        Assert.True(composite.IsSupported(path));
        var result = await composite.LoadAsync(path);
        Assert.Equal(BookLoadStatus.Success, result.Status);
        Assert.Equal(new[] { "Заголовок", "Текст книги." }, result.Document!.Blocks.Select(block => block.Text));
    }

    [Fact]
    public async Task LoadAsync_RejectsInvalidUtf8()
    {
        var path = Path.Combine(_tempDir, "invalid.md");
        await File.WriteAllBytesAsync(path, [0xFF, 0xFE, 0xFA]);

        var error = await Assert.ThrowsAsync<BookFormatException>(() => _loader.LoadAsync(path));
        Assert.Contains("UTF-8", error.Message);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
