using System.IO.Compression;
using System.Text;
using BookSpeaker.Core.Formats;
using BookSpeaker.Core.Models;
using BookSpeaker.Formats.Loaders;
using Xunit;

namespace BookSpeaker.Formats.Tests;

public sealed class Fb2ZipBookLoaderTests : IDisposable
{
    private readonly string _tempDir;
    private readonly Fb2ZipBookLoader _loader = new(new Fb2BookLoader());

    public Fb2ZipBookLoaderTests()
    {
        EncodingRegistration.EnsureRegistered();
        _tempDir = Path.Combine(Path.GetTempPath(), $"BookSpeakerZipTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    private static string BuildSimpleFb2(string title, string paragraph) =>
        $"""
        <?xml version="1.0" encoding="utf-8"?>
        <FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0">
          <description><title-info><book-title>{title}</book-title></title-info></description>
          <body><section><p>{paragraph}</p></section></body>
        </FictionBook>
        """;

    private string CreateZip(string fileName, params (string EntryName, string Content)[] entries)
    {
        var path = Path.Combine(_tempDir, fileName);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var (entryName, content) in entries)
        {
            var entry = archive.CreateEntry(entryName);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(content);
        }

        return path;
    }

    [Fact]
    public async Task LoadAsync_SingleFb2InZip_LoadsDirectlyWithoutExtractingToDisk()
    {
        var zipPath = CreateZip(
            "single.fb2.zip",
            ("novel.fb2", BuildSimpleFb2("Книга из архива", "Текст внутри архива.")));

        var filesBefore = Directory.GetFiles(_tempDir);
        var result = await _loader.LoadAsync(zipPath);
        var filesAfter = Directory.GetFiles(_tempDir);

        Assert.Equal(BookLoadStatus.Success, result.Status);
        var doc = Assert.IsType<BookDocument>(result.Document);
        Assert.Equal("Книга из архива", doc.Title);
        Assert.Equal("novel.fb2", doc.ArchiveEntryName);
        Assert.Single(doc.Blocks);
        Assert.Equal("Текст внутри архива.", doc.Blocks[0].Text);
        Assert.Equal(filesBefore.Length, filesAfter.Length);
    }

    [Fact]
    public async Task LoadAsync_MultipleFb2InZip_RequestsSelectionThenLoadsChosenEntry()
    {
        var zipPath = CreateZip(
            "multi.fb2.zip",
            ("book1.fb2", BuildSimpleFb2("Первая книга", "Текст первой.")),
            ("folder/book2.fb2", BuildSimpleFb2("Вторая книга", "Текст второй.")));

        var firstResult = await _loader.LoadAsync(zipPath);
        Assert.Equal(BookLoadStatus.RequiresArchiveEntrySelection, firstResult.Status);
        Assert.Equal(2, firstResult.AvailableArchiveEntries.Count);

        var secondResult = await _loader.LoadAsync(
            zipPath,
            new BookLoadOptions(ArchiveEntryName: "folder/book2.fb2"));

        Assert.Equal(BookLoadStatus.Success, secondResult.Status);
        Assert.Equal("Вторая книга", secondResult.Document!.Title);
        Assert.Equal("Текст второй.", secondResult.Document.Blocks[0].Text);
    }

    [Fact]
    public async Task LoadAsync_CorruptedZip_ThrowsBookFormatException()
    {
        var path = Path.Combine(_tempDir, "broken.fb2.zip");
        await File.WriteAllBytesAsync(path, [0x10, 0x20, 0x30, 0x40, 0x50]);

        await Assert.ThrowsAsync<BookFormatException>(() => _loader.LoadAsync(path));
    }

    [Fact]
    public async Task LoadAsync_ExceedingMaxEntriesLimit_ThrowsBookFormatException()
    {
        var entries = Enumerable.Range(1, 5)
            .Select(i => ($"book{i}.fb2", BuildSimpleFb2($"Книга {i}", "Абзац.")))
            .ToArray();
        var zipPath = CreateZip("many.fb2.zip", entries);

        var strictLimits = new ArchiveSecurityLimits(MaxEntries: 3);
        await Assert.ThrowsAsync<BookFormatException>(() =>
            _loader.LoadAsync(zipPath, new BookLoadOptions(ArchiveLimits: strictLimits)));
    }

    [Fact]
    public async Task LoadAsync_ExceedingMaxUncompressedBytesLimit_ThrowsBookFormatException()
    {
        var largeParagraph = new string('А', 20_000);
        var zipPath = CreateZip(
            "large.fb2.zip",
            ("big.fb2", BuildSimpleFb2("Большая книга", largeParagraph)));

        var strictLimits = new ArchiveSecurityLimits(
            MaxEntries: 10,
            MaxTotalUncompressedBytes: 1024,
            MaxSingleEntryUncompressedBytes: 1024);

        await Assert.ThrowsAsync<BookFormatException>(() =>
            _loader.LoadAsync(zipPath, new BookLoadOptions(ArchiveLimits: strictLimits)));
    }

    [Fact]
    public async Task LoadAsync_ZipWithoutFb2Entries_ThrowsBookFormatException()
    {
        var zipPath = CreateZip("nofb2.fb2.zip", ("readme.txt", "Не книга"));

        await Assert.ThrowsAsync<BookFormatException>(() => _loader.LoadAsync(zipPath));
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
