using System.Text;
using System.Text.Json;
using BookSpeaker.Core.Models;

namespace BookSpeaker.Core.Storage;

/// <summary>
/// Хранилище настроек в JSON с атомарной записью и устойчивостью к повреждению файла.
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly AppPaths _paths;
    private readonly IDiagnosticLogger? _logger;
    private readonly SemaphoreSlim _ioLock = new(1, 1);

    public JsonSettingsStore(AppPaths paths, IDiagnosticLogger? logger = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _logger = logger;
    }

    public async Task<SettingsLoadResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_paths.SettingsFilePath))
            {
                return new SettingsLoadResult(new AppSettings().ClampValues(), false, null);
            }

            try
            {
                var json = await File.ReadAllTextAsync(_paths.SettingsFilePath, Encoding.UTF8, cancellationToken)
                    .ConfigureAwait(false);

                if (string.IsNullOrWhiteSpace(json))
                {
                    BackupCorruptedFile();
                    return new SettingsLoadResult(
                        new AppSettings().ClampValues(),
                        true,
                        "Файл настроек был пуст и сброшен к значениям по умолчанию.");
                }

                var parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (parsed is null)
                {
                    BackupCorruptedFile();
                    return new SettingsLoadResult(
                        new AppSettings().ClampValues(),
                        true,
                        "Файл настроек повреждён и сброшен к значениям по умолчанию.");
                }

                return new SettingsLoadResult(parsed.ClampValues(), false, null);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                _logger?.Warning($"Не удалось прочитать файл настроек ({ex.GetType().Name}). Применены значения по умолчанию.");
                BackupCorruptedFile();
                return new SettingsLoadResult(
                    new AppSettings().ClampValues(),
                    true,
                    "Файл настроек был повреждён. Приложение запущено с настройками по умолчанию.");
            }
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await WriteAtomicallyAsync(settings, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public void SaveSync(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        _ioLock.Wait();
        try
        {
            WriteAtomicallySync(settings);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private async Task WriteAtomicallyAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_paths.RootDirectory);

        var payload = JsonSerializer.SerializeToUtf8Bytes(settings.ClampValues(), JsonOptions);
        var tempPath = Path.Combine(_paths.RootDirectory, $"settings.{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var fs = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: true))
            {
                await fs.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
                await fs.FlushAsync(cancellationToken).ConfigureAwait(false);
                fs.Flush(flushToDisk: true);
            }

            ReplaceTargetFile(tempPath, _paths.SettingsFilePath);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private void WriteAtomicallySync(AppSettings settings)
    {
        Directory.CreateDirectory(_paths.RootDirectory);

        var payload = JsonSerializer.SerializeToUtf8Bytes(settings.ClampValues(), JsonOptions);
        var tempPath = Path.Combine(_paths.RootDirectory, $"settings.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var fs = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: false))
            {
                fs.Write(payload, 0, payload.Length);
                fs.Flush(flushToDisk: true);
            }

            ReplaceTargetFile(tempPath, _paths.SettingsFilePath);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private static void ReplaceTargetFile(string tempPath, string targetPath)
    {
        if (File.Exists(targetPath))
        {
            File.Move(tempPath, targetPath, overwrite: true);
        }
        else
        {
            File.Move(tempPath, targetPath);
        }
    }

    private void BackupCorruptedFile()
    {
        try
        {
            if (File.Exists(_paths.SettingsFilePath))
            {
                var backupName = $"settings.corrupted.{DateTime.UtcNow:yyyyMMddHHmmss}.json";
                var backupPath = Path.Combine(_paths.RootDirectory, backupName);
                File.Move(_paths.SettingsFilePath, backupPath, overwrite: true);
            }
        }
        catch
        {
            // Игнорируем сбой резервного копирования повреждённого файла.
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Игнорируем ошибку очистки временного файла.
        }
    }
}
