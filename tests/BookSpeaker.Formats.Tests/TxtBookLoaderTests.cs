using System.Text;
using BookSpeaker.Core.Formats;
using BookSpeaker.Core.Models;
using BookSpeaker.Formats.Loaders;
using Xunit;

namespace BookSpeaker.Formats.Tests;

public sealed class TxtBookLoaderTests : IDisposable
{
    private readonly string _tempDir;
    private readonly TxtBookLoader _loader = new();

    public TxtBookLoaderTests()
    {
        EncodingRegistration.EnsureRegistered();
        _tempDir = Path.Combine(Path.GetTempPath(), $"BookSpeakerTxtTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task LoadAsync_Utf8WithBom_LoadsCorrectly()
    {
        var path = Path.Combine(_tempDir, "utf8-bom.txt");
        await File.WriteAllTextAsync(path, "Первый абзац.\r\n\r\nВторой абзац.", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var result = await _loader.LoadAsync(path);

        Assert.Equal(BookLoadStatus.Success, result.Status);
        var doc = Assert.IsType<BookDocument>(result.Document);
        Assert.Equal("utf-8", doc.SourceEncodingName);
        Assert.Equal(["Первый абзац.", "Второй абзац."], doc.Blocks.Select(b => b.Text).ToList());
    }

    [Fact]
    public async Task LoadAsync_StrictUtf8WithoutBom_LoadsCorrectly()
    {
        var path = Path.Combine(_tempDir, "utf8-nobom.txt");
        await File.WriteAllTextAsync(path, "Строка один.\nСтрока два.", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var result = await _loader.LoadAsync(path);

        Assert.Equal(BookLoadStatus.Success, result.Status);
        var doc = Assert.IsType<BookDocument>(result.Document);
        Assert.Equal(["Строка один.", "Строка два."], doc.Blocks.Select(b => b.Text).ToList());
    }

    [Fact]
    public async Task LoadAsync_Utf16LeWithBom_LoadsCorrectly()
    {
        var path = Path.Combine(_tempDir, "utf16.txt");
        await File.WriteAllTextAsync(path, "Текст в кодировке UTF-16.", new UnicodeEncoding(bigEndian: false, byteOrderMark: true));

        var result = await _loader.LoadAsync(path);

        Assert.Equal(BookLoadStatus.Success, result.Status);
        Assert.Equal("Текст в кодировке UTF-16.", result.Document!.Blocks[0].Text);
    }

    [Fact]
    public async Task LoadAsync_Windows1251WithoutBom_RequestsEncodingSelectionThenLoadsWith1251()
    {
        var path = Path.Combine(_tempDir, "cp1251.txt");
        var cp1251 = Encoding.GetEncoding(1251);
        await File.WriteAllBytesAsync(path, cp1251.GetBytes("Привет из Windows-1251!\r\n\r\nВторой абзац."));

        var firstResult = await _loader.LoadAsync(path);

        Assert.Equal(BookLoadStatus.RequiresEncodingSelection, firstResult.Status);
        Assert.Contains(firstResult.SuggestedEncodings, e =>
            string.Equals(e.WebName, "windows-1251", StringComparison.OrdinalIgnoreCase));

        var secondResult = await _loader.LoadAsync(path, new BookLoadOptions(EncodingName: "windows-1251"));

        Assert.Equal(BookLoadStatus.Success, secondResult.Status);
        var doc = Assert.IsType<BookDocument>(secondResult.Document);
        Assert.Equal("windows-1251", doc.SourceEncodingName);
        Assert.Equal(["Привет из Windows-1251!", "Второй абзац."], doc.Blocks.Select(b => b.Text).ToList());
    }

    [Fact]
    public async Task CompositeLoader_UnsupportedExtension_ThrowsBookFormatException()
    {
        var composite = CompositeBookLoader.CreateDefault();
        var epubPath = Path.Combine(_tempDir, "future.epub");
        await File.WriteAllTextAsync(epubPath, "placeholder");

        Assert.False(composite.IsSupported(epubPath));
        await Assert.ThrowsAsync<BookFormatException>(() => composite.LoadAsync(epubPath));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Игнорируем очистку.
        }
    }
}
