using System.Text;
using BookSpeaker.Core.Formats;
using BookSpeaker.Core.Models;
using BookSpeaker.Formats.Loaders;
using Xunit;

namespace BookSpeaker.Formats.Tests;

public sealed class Fb2BookLoaderTests : IDisposable
{
    private readonly string _tempDir;
    private readonly Fb2BookLoader _loader = new();

    public Fb2BookLoaderTests()
    {
        EncodingRegistration.EnsureRegistered();
        _tempDir = Path.Combine(Path.GetTempPath(), $"BookSpeakerFb2Tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task LoadAsync_NamespaceNestedFormattingPoemsAndNotes_ParsesAccurately()
    {
        const string fb2Xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0" xmlns:l="http://www.w3.org/1999/xlink">
              <description>
                <title-info>
                  <author>
                    <first-name>Иван</first-name>
                    <middle-name>Петрович</middle-name>
                    <last-name>Тестов</last-name>
                  </author>
                  <book-title>Путешествие сквозь строки</book-title>
                  <annotation>
                    <p>Служебная аннотация из метаданных не должна попасть в чтение.</p>
                  </annotation>
                </title-info>
              </description>
              <body>
                <title><p>Путешествие сквозь строки</p></title>
                <epigraph>
                  <p>Эпиграф к книге.</p>
                </epigraph>
                <section>
                  <title><p>Глава 1</p></title>
                  <p>Обычный текст с <emphasis>курсивом</emphasis>, <strong>жирным</strong> и <style name="x">вложенным <strong>выделением</strong></style>.</p>
                  <poem>
                    <stanza>
                      <v>Первая строка стиха,</v>
                      <v>Вторая строка стиха.</v>
                    </stanza>
                  </poem>
                </section>
                <section>
                  <title><p>Глава 2</p></title>
                  <p>Завершающий абзац второй главы.</p>
                </section>
              </body>
              <body name="notes">
                <section id="n1">
                  <title><p>1</p></title>
                  <p>Текст примечания, исключённый из основного потока.</p>
                </section>
              </body>
              <binary id="cover.jpg" content-type="image/jpeg">U09NRUJBU0U2NERBVEE=</binary>
            </FictionBook>
            """;

        var path = Path.Combine(_tempDir, "book.fb2");
        await File.WriteAllTextAsync(path, fb2Xml, new UTF8Encoding(false));

        var result = await _loader.LoadAsync(path);

        Assert.Equal(BookLoadStatus.Success, result.Status);
        var doc = Assert.IsType<BookDocument>(result.Document);

        Assert.Equal("Путешествие сквозь строки", doc.Title);
        Assert.Single(doc.Authors);
        Assert.Equal("Иван Петрович Тестов", doc.Authors[0]);
        Assert.Equal(2, doc.Chapters.Count);
        Assert.Equal("Глава 1", doc.Chapters[0].Title);
        Assert.Equal("Глава 2", doc.Chapters[1].Title);

        // Проверяем точный порядок блоков и вложенное форматирование.
        var texts = doc.Blocks.Select(b => b.Text).ToList();
        Assert.Equal(
        [
            "Путешествие сквозь строки",
            "Эпиграф к книге.",
            "Глава 1",
            "Обычный текст с курсивом, жирным и вложенным выделением.",
            "Первая строка стиха,",
            "Вторая строка стиха.",
            "Глава 2",
            "Завершающий абзац второй главы."
        ], texts);

        Assert.Equal(BookBlockKind.PoemLine, doc.Blocks[4].Kind);
        Assert.Equal(BookBlockKind.PoemLine, doc.Blocks[5].Kind);

        // Метаданные, бинарные вложения и примечания не должны попадать в основной поток.
        Assert.DoesNotContain(doc.Blocks, b => b.Text.Contains("Служебная аннотация"));
        Assert.DoesNotContain(doc.Blocks, b => b.Text.Contains("U09NRUJBU0U2NERBVEE"));
        Assert.DoesNotContain(doc.Blocks, b => b.Text.Contains("Текст примечания"));

        // Примечания сохранены отдельно.
        Assert.Contains(doc.NotesBlocks, n => n.Text.Contains("Текст примечания"));
    }

    [Fact]
    public async Task LoadAsync_Windows1251Xml_DecodesCyrillicCorrectly()
    {
        const string fb2Xml = """
            <?xml version="1.0" encoding="windows-1251"?>
            <FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0">
              <description>
                <title-info>
                  <book-title>Книга в кодировке 1251</book-title>
                </title-info>
              </description>
              <body>
                <section>
                  <p>Привет из кодировки Windows-1251!</p>
                </section>
              </body>
            </FictionBook>
            """;

        var path = Path.Combine(_tempDir, "win1251.fb2");
        var cp1251 = Encoding.GetEncoding(1251);
        await File.WriteAllBytesAsync(path, cp1251.GetBytes(fb2Xml));

        var result = await _loader.LoadAsync(path);

        Assert.Equal(BookLoadStatus.Success, result.Status);
        var doc = Assert.IsType<BookDocument>(result.Document);
        Assert.Equal("Книга в кодировке 1251", doc.Title);
        Assert.Single(doc.Blocks);
        Assert.Equal("Привет из кодировки Windows-1251!", doc.Blocks[0].Text);
    }

    [Fact]
    public async Task LoadAsync_WithDtdOrExternalEntity_ThrowsBookFormatException()
    {
        const string maliciousXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <!DOCTYPE FictionBook [
              <!ENTITY xxe SYSTEM "file:///C:/Windows/win.ini">
            ]>
            <FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0">
              <body><section><p>&xxe;</p></section></body>
            </FictionBook>
            """;

        var path = Path.Combine(_tempDir, "xxe.fb2");
        await File.WriteAllTextAsync(path, maliciousXml, new UTF8Encoding(false));

        var ex = await Assert.ThrowsAsync<BookFormatException>(() => _loader.LoadAsync(path));
        Assert.Contains("DTD", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task LoadAsync_CorruptedXml_ThrowsBookFormatException()
    {
        var path = Path.Combine(_tempDir, "broken.fb2");
        await File.WriteAllTextAsync(path, "<FictionBook><body><p>Незакрытый тег", new UTF8Encoding(false));

        await Assert.ThrowsAsync<BookFormatException>(() => _loader.LoadAsync(path));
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
