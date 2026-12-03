using System.Text;

namespace BookSpeaker.Core.Storage;

public interface IDiagnosticLogger
{
    string LogsDirectory { get; }
    void Info(string message);
    void Warning(string message);
    void Error(string message, Exception? exception = null);
}

/// <summary>
/// Диагностический файловый логгер.
/// ВАЖНО: Никогда не передавать в логгер текст книг или содержимое абзацев.
/// </summary>
public sealed class DiagnosticLogger : IDiagnosticLogger
{
    private readonly AppPaths _paths;
    private readonly object _writeLock = new();

    public DiagnosticLogger(AppPaths paths)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    }

    public string LogsDirectory => _paths.LogsDirectory;

    public void Info(string message) => WriteEntry("INFO", message, null);

    public void Warning(string message) => WriteEntry("WARN", message, null);

    public void Error(string message, Exception? exception = null) => WriteEntry("ERROR", message, exception);

    private void WriteEntry(string level, string message, Exception? exception)
    {
        try
        {
            lock (_writeLock)
            {
                Directory.CreateDirectory(_paths.LogsDirectory);
                var logPath = _paths.GetCurrentLogFilePath();
                var builder = new StringBuilder();
                builder.Append('[')
                    .Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz"))
                    .Append("] [")
                    .Append(level)
                    .Append("] ")
                    .AppendLine(message);

                if (exception is not null)
                {
                    builder.AppendLine($"  Exception: {exception.GetType().FullName}: {exception.Message}");
                    if (!string.IsNullOrWhiteSpace(exception.StackTrace))
                    {
                        builder.AppendLine(exception.StackTrace);
                    }
                }

                File.AppendAllText(logPath, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
        }
        catch
        {
            // Ошибка логирования не должна прерывать работу приложения.
        }
    }
}
