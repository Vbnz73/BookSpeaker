using System.IO.Compression;
using BookSpeaker.Core.Formats;
using BookSpeaker.Core.Models;
using BookSpeaker.Formats.Security;

namespace BookSpeaker.Formats.Loaders;

/// <summary>
/// Загрузчик книг из архивов .fb2.zip без распаковки на диск и с защитой от zip-бомб.
/// </summary>
public sealed class Fb2ZipBookLoader : IBookFormatLoader
{
    private readonly Fb2BookLoader _fb2Loader;

    public Fb2ZipBookLoader(Fb2BookLoader fb2Loader)
    {
        _fb2Loader = fb2Loader ?? throw new ArgumentNullException(nameof(fb2Loader));
    }

    public bool CanLoad(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        return filePath.EndsWith(".fb2.zip", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<BookLoadResult> LoadAsync(
        string filePath,
        BookLoadOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        EncodingRegistration.EnsureRegistered();

        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("Файл архива не найден.", filePath);
        }

        var limits = options?.ArchiveLimits ?? new ArchiveSecurityLimits();
        var fingerprint = await BookFileFingerprint.FromFileAsync(filePath, cancellationToken).ConfigureAwait(false);

        await using var fileStream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 81920,
            useAsync: true);

        ZipArchive archive;
        try
        {
            archive = new ZipArchive(fileStream, ZipArchiveMode.Read, leaveOpen: false);
        }
        catch (InvalidDataException ex)
        {
            throw new BookFormatException("Не удалось открыть архив .fb2.zip: файл повреждён или не является корректным ZIP-архивом.", ex);
        }

        using (archive)
        {
            ValidateArchiveMetadata(archive, limits, cancellationToken);

            var fb2Entries = archive.Entries
                .Where(IsValidFb2Entry)
                .ToList();

            if (fb2Entries.Count == 0)
            {
                throw new BookFormatException("В архиве .fb2.zip не найдено ни одного файла формата .fb2.");
            }

            ZipArchiveEntry selectedEntry;
            if (!string.IsNullOrWhiteSpace(options?.ArchiveEntryName))
            {
                selectedEntry = fb2Entries.FirstOrDefault(e =>
                    string.Equals(e.FullName, options.ArchiveEntryName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new BookFormatException($"Выбранный файл «{options.ArchiveEntryName}» не найден в архиве.");
            }
            else if (fb2Entries.Count > 1)
            {
                var available = fb2Entries
                    .Select(e => new ArchiveBookEntry(
                        e.FullName,
                        Path.GetFileName(e.FullName),
                        e.Length))
                    .ToList();
                return BookLoadResult.ArchiveSelectionRequired(available);
            }
            else
            {
                selectedEntry = fb2Entries[0];
            }

            var maxAllowedForEntry = Math.Min(limits.MaxSingleEntryUncompressedBytes, limits.MaxTotalUncompressedBytes);
            if (selectedEntry.Length > maxAllowedForEntry)
            {
                throw new BookFormatException(
                    $"Размер распакованного файла «{selectedEntry.Name}» превышает допустимый лимит ({maxAllowedForEntry / (1024 * 1024)} МБ).");
            }

            try
            {
                await using var rawEntryStream = selectedEntry.Open();
                await using var boundedStream = new BoundedReadStream(
                    rawEntryStream,
                    maxAllowedForEntry,
                    $"Объём распакованных данных файла «{selectedEntry.Name}» превысил допустимый лимит безопасности.");

                var document = await _fb2Loader.ParseStreamAsync(
                    boundedStream,
                    filePath,
                    selectedEntry.FullName,
                    fingerprint,
                    cancellationToken).ConfigureAwait(false);

                return BookLoadResult.Success(document);
            }
            catch (InvalidDataException ex)
            {
                throw new BookFormatException($"Ошибка распаковки файла «{selectedEntry.Name}» из архива: данные повреждены.", ex);
            }
        }
    }

    private static void ValidateArchiveMetadata(
        ZipArchive archive,
        ArchiveSecurityLimits limits,
        CancellationToken cancellationToken)
    {
        if (archive.Entries.Count > limits.MaxEntries)
        {
            throw new BookFormatException(
                $"Архив содержит слишком много записей ({archive.Entries.Count} при лимите {limits.MaxEntries}) и отклонён из соображений безопасности.");
        }

        long totalDeclaredSize = 0;
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (entry.Length < 0)
            {
                throw new BookFormatException("Обнаружен некорректный размер записи в ZIP-архиве.");
            }

            if (entry.Length > limits.MaxSingleEntryUncompressedBytes)
            {
                throw new BookFormatException(
                    $"Запись «{entry.Name}» в архиве превышает допустимый размер ({limits.MaxSingleEntryUncompressedBytes / (1024 * 1024)} МБ).");
            }

            totalDeclaredSize += entry.Length;
            if (totalDeclaredSize > limits.MaxTotalUncompressedBytes)
            {
                throw new BookFormatException(
                    $"Суммарный объём распакованных данных архива превышает допустимый лимит ({limits.MaxTotalUncompressedBytes / (1024 * 1024)} МБ).");
            }
        }
    }

    private static bool IsValidFb2Entry(ZipArchiveEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Name))
        {
            return false;
        }

        if (entry.FullName.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return entry.Name.EndsWith(".fb2", StringComparison.OrdinalIgnoreCase);
    }
}
