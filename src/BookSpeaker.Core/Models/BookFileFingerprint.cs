using System.Security.Cryptography;

namespace BookSpeaker.Core.Models;

/// <summary>
/// Отпечаток исходного файла книги для обнаружения его изменений между запусками.
/// </summary>
public sealed record BookFileFingerprint(
    long FileSizeBytes,
    DateTime LastWriteTimeUtc,
    string ContentSha256)
{
    public static BookFileFingerprint FromFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var fileInfo = new FileInfo(filePath);
        using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 81920,
            useAsync: false);

        var hashBytes = SHA256.HashData(stream);
        return new BookFileFingerprint(
            fileInfo.Length,
            fileInfo.LastWriteTimeUtc,
            Convert.ToHexString(hashBytes));
    }

    public static async Task<BookFileFingerprint> FromFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var fileInfo = new FileInfo(filePath);
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 81920,
            useAsync: true);

        var hashBytes = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return new BookFileFingerprint(
            fileInfo.Length,
            fileInfo.LastWriteTimeUtc,
            Convert.ToHexString(hashBytes));
    }

    public bool MatchesContent(BookFileFingerprint? other)
    {
        if (other is null)
        {
            return false;
        }

        return FileSizeBytes == other.FileSizeBytes
            && string.Equals(ContentSha256, other.ContentSha256, StringComparison.OrdinalIgnoreCase);
    }
}
