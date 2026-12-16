using BookSpeaker.Core.Formats;

namespace BookSpeaker.Formats.Loaders;

/// <summary>
/// Единый загрузчик книг, выбирающий подходящую реализацию по расширению файла
/// и выполняющий загрузку вне UI-потока с поддержкой отмены.
/// </summary>
public sealed class CompositeBookLoader : IBookLoader
{
    private readonly IReadOnlyList<IBookFormatLoader> _loaders;

    public CompositeBookLoader(IEnumerable<IBookFormatLoader> loaders)
    {
        _loaders = loaders?.ToList() ?? throw new ArgumentNullException(nameof(loaders));
    }

    public static CompositeBookLoader CreateDefault()
    {
        EncodingRegistration.EnsureRegistered();
        var fb2Loader = new Fb2BookLoader();
        var fb2ZipLoader = new Fb2ZipBookLoader(fb2Loader);
        var txtLoader = new TxtBookLoader();
        var markdownLoader = new MarkdownBookLoader();

        // Порядок важен: .fb2.zip проверяется до .fb2.
        return new CompositeBookLoader([fb2ZipLoader, fb2Loader, txtLoader, markdownLoader]);
    }

    public bool IsSupported(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        return _loaders.Any(l => l.CanLoad(filePath));
    }

    public Task<BookLoadResult> LoadAsync(
        string filePath,
        BookLoadOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var loader = _loaders.FirstOrDefault(l => l.CanLoad(filePath));
        if (loader is null)
        {
            var ext = Path.GetExtension(filePath);
            throw new BookFormatException(
                $"Формат файла «{ext}» не поддерживается в MVP. Поддерживаемые форматы: .fb2, .fb2.zip, .txt, .md.");
        }

        return Task.Run(
            () => loader.LoadAsync(filePath, options, cancellationToken),
            cancellationToken);
    }
}
