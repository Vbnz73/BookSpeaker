using BookSpeaker.Core.Models;
using BookSpeaker.Core.Services;
using BookSpeaker.Core.Storage;
using Xunit;

namespace BookSpeaker.Core.Tests;

public sealed class BookmarkTests
{
    [Fact]
    public void CreateAndResolve_UsesExactBlockWhenBookIsUnchanged()
    {
        var document = CreateDocument("Первый абзац.", "Важный фрагмент текста.", "Последний абзац.");
        var bookmark = BookBookmark.Create(document, 1, "Важное место", "Перечитать позже");

        var result = BookmarkAnchorResolver.Resolve(document, bookmark);

        Assert.True(result.IsResolved);
        Assert.True(result.IsExact);
        Assert.Equal(1, result.BlockIndex);
    }

    [Fact]
    public void Resolve_FindsMovedBlockByContentHash()
    {
        var original = CreateDocument("Начало.", "Абзац, который нужно сохранить.", "Конец.");
        var bookmark = BookBookmark.Create(original, 1, "Место");
        var changed = CreateDocument("Новый вступительный абзац.", "Начало.", "Абзац, который нужно сохранить.", "Конец.");

        var result = BookmarkAnchorResolver.Resolve(changed, bookmark);

        Assert.True(result.IsResolved);
        Assert.False(result.IsExact);
        Assert.Equal(2, result.BlockIndex);
    }

    [Fact]
    public void Resolve_DoesNotGuessWhenIdenticalAnchorsAreAmbiguous()
    {
        var original = CreateDocument("Начало.", "Другой текст.", "Одинаковый абзац.");
        var bookmark = BookBookmark.Create(original, 2, "Место");
        var changed = CreateDocument("Новая глава.", "Одинаковый абзац.", "Что-то ещё.", "Одинаковый абзац.");

        var result = BookmarkAnchorResolver.Resolve(changed, bookmark);

        Assert.False(result.IsResolved);
        Assert.NotNull(result.Message);
    }

    [Fact]
    public void Resolve_DoesNotAttachBookmarkToTextFoundOnlyInsideAnotherBlock()
    {
        var original = CreateDocument("Начало.", "Старый абзац с важным фрагментом.", "Конец.");
        var bookmark = BookBookmark.Create(original, 1, "Место");
        var changed = CreateDocument(
            "Начало.",
            "Пояснение: Старый абзац с важным фрагментом. Это уже другой абзац.",
            "Конец.");

        var result = BookmarkAnchorResolver.Resolve(changed, bookmark);

        Assert.False(result.IsResolved);
        Assert.Null(result.BlockIndex);
    }

    [Fact]
    public async Task JsonBookmarkStore_PersistsBookmarksSeparatelyByBook()
    {
        var root = Path.Combine(Path.GetTempPath(), "BookSpeakerBookmarksTests", Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(root);
            var store = new JsonBookmarkStore(paths);
            var document = CreateDocument("Первый абзац.", "Второй абзац.");
            var bookmark = BookBookmark.Create(document, 1, "Продолжить отсюда");

            await store.SaveForBookAsync(document.GetStorageKey(), new[] { bookmark });
            var loaded = await store.LoadForBookAsync(document.GetStorageKey());
            var otherBook = await store.LoadForBookAsync("another-book");

            Assert.Single(loaded);
            Assert.Equal(bookmark.Id, loaded[0].Id);
            Assert.Equal("Продолжить отсюда", loaded[0].Title);
            Assert.Empty(otherBook);
            Assert.True(File.Exists(paths.BookmarksFilePath));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private static BookDocument CreateDocument(params string[] paragraphs) => new()
    {
        Id = "bookmark-test",
        SourcePath = @"C:\Books\bookmark-test.txt",
        Title = "Тест закладок",
        Blocks = paragraphs.Select((text, index) =>
            new BookBlock(index, "chapter-1", BookBlockKind.Paragraph, text)).ToArray()
    };
}

