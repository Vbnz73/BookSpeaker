using System.Text.Json;
using BookSpeaker.Core.Models;

namespace BookSpeaker.Core.Storage;

/// <summary>
/// Отдельное JSON-хранилище закладок. Запись атомарная и не затрагивает настройки чтения.
/// </summary>
public sealed class JsonBookmarkStore : IBookmarkStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _filePath;
    private readonly SemaphoreSlim _ioLock = new(1, 1);

    public JsonBookmarkStore(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _filePath = paths.BookmarksFilePath;
    }

    public async Task<IReadOnlyList<BookBookmark>> LoadForBookAsync(
        string bookStorageKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bookStorageKey);
        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_filePath))
                return Array.Empty<BookBookmark>();

            var json = await File.ReadAllTextAsync(_filePath, cancellationToken).ConfigureAwait(false);
            var all = JsonSerializer.Deserialize<Dictionary<string, List<BookBookmark>>>(json, JsonOptions)
                ?? new Dictionary<string, List<BookBookmark>>(StringComparer.OrdinalIgnoreCase);

            return all.TryGetValue(bookStorageKey, out var bookmarks)
                ? bookmarks.OrderBy(item => item.BlockIndexHint).ThenBy(item => item.CreatedUtc).ToArray()
                : Array.Empty<BookBookmark>();
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SaveForBookAsync(
        string bookStorageKey,
        IReadOnlyList<BookBookmark> bookmarks,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bookStorageKey);
        ArgumentNullException.ThrowIfNull(bookmarks);

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            Dictionary<string, List<BookBookmark>> all;
            if (File.Exists(_filePath))
            {
                var json = await File.ReadAllTextAsync(_filePath, cancellationToken).ConfigureAwait(false);
                all = JsonSerializer.Deserialize<Dictionary<string, List<BookBookmark>>>(json, JsonOptions)
                    ?? new Dictionary<string, List<BookBookmark>>(StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                all = new Dictionary<string, List<BookBookmark>>(StringComparer.OrdinalIgnoreCase);
            }

            all[bookStorageKey] = bookmarks.ToList();
            var payload = JsonSerializer.SerializeToUtf8Bytes(all, JsonOptions);
            var tempPath = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await using (var stream = new FileStream(
                    tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    4096, useAsync: true))
                {
                    await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                    stream.Flush(flushToDisk: true);
                }

                File.Move(tempPath, _filePath, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                throw;
            }
        }
        finally
        {
            _ioLock.Release();
        }
    }
}
