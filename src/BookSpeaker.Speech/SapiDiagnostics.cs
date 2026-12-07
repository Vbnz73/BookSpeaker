using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using BookSpeaker.Core.Models;

namespace BookSpeaker.Speech;

public sealed record DiagnosticsSnapshot(
    string AppVersion,
    bool Is64BitProcess,
    string ProcessArchitecture,
    string FrameworkDescription,
    string OsDescription,
    string SettingsPath,
    string LogsDirectory,
    IReadOnlyList<VoiceDescriptor> Voices,
    string? SpeechInitializationError)
{
    public string ToFormattedReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Приложение: BookSpeaker {AppVersion}");
        sb.AppendLine($"Разрядность процесса: x64 (64-разрядный) [{ProcessArchitecture}]");
        sb.AppendLine($"Среда выполнения: {FrameworkDescription}");
        sb.AppendLine($"Операционная система: {OsDescription}");
        sb.AppendLine($"Файл настроек: {SettingsPath}");
        sb.AppendLine($"Папка логов: {LogsDirectory}");
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(SpeechInitializationError))
        {
            sb.AppendLine("Ошибка инициализации речевых движков:");
            sb.AppendLine(SpeechInitializationError);
            sb.AppendLine();
        }

        var piperCount = Voices.Count(v => string.Equals(v.Engine, "Piper", StringComparison.OrdinalIgnoreCase));
        var sapiCount = Voices.Count(v => string.Equals(v.Engine, "SAPI5", StringComparison.OrdinalIgnoreCase));
        var sileroCount = Voices.Count(v =>
            v.Id.Contains(@"TokenEnums\SileroTTS", StringComparison.OrdinalIgnoreCase)
            || v.Description.Contains("Silero", StringComparison.OrdinalIgnoreCase));

        sb.AppendLine($"Доступные голоса: всего {Voices.Count} (Piper: {piperCount}, SAPI5: {sapiCount}, Silero SAPI5: {sileroCount}):");
        if (Voices.Count == 0)
        {
            sb.AppendLine("  (речевые голоса не обнаружены)");
            sb.AppendLine();
            sb.AppendLine(SapiDiagnostics.NoVoicesInstruction);
        }
        else
        {
            for (var i = 0; i < Voices.Count; i++)
            {
                var voice = Voices[i];
                sb.AppendLine($"  {i + 1}. {voice.Name} [{voice.Engine}/{voice.Architecture}] | Язык: {voice.CultureName} | Пол: {voice.Gender} | Возраст: {voice.Age}");
                if (!string.IsNullOrWhiteSpace(voice.Description))
                    sb.AppendLine($"     Описание: {voice.Description}");
            }
        }

        return sb.ToString();
    }
}

/// <summary>
/// Собирает диагностические сведения о речевых движках и среде выполнения.
/// </summary>
public static class SapiDiagnostics
{
    public const string DefaultTestPhrase =
        "Проверка озвучивания BookSpeaker. Приложение работает в шестидесятичетырёхразрядном режиме.";

    public const string NoVoicesInstruction =
        "Речевые голоса не найдены.\n\n" +
        "BookSpeaker поддерживает встроенные голоса Piper Mari и Дедок, а также установленные 64-разрядные голоса SAPI5.\n\n" +
        "Что проверить:\n" +
        "1. Убедитесь, что установлен Piper runtime (для голосов Mari и Дедок).\n" +
        "2. Если используете SAPI5, установите совместимый 64-разрядный речевой движок.\n" +
        "3. Нажмите «Обновить» или перезапустите BookSpeaker.\n" +
        "4. Подробности смотрите в диагностическом отчёте.";

    public static DiagnosticsSnapshot Collect(
        Assembly entryAssembly,
        string settingsPath,
        string logsDirectory,
        IReadOnlyList<VoiceDescriptor> voices,
        string? speechInitError)
    {
        var version = entryAssembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? entryAssembly.GetName().Version?.ToString()
            ?? "1.0.0";

        return new DiagnosticsSnapshot(
            AppVersion: version,
            Is64BitProcess: Environment.Is64BitProcess,
            ProcessArchitecture: RuntimeInformation.ProcessArchitecture.ToString(),
            FrameworkDescription: RuntimeInformation.FrameworkDescription,
            OsDescription: RuntimeInformation.OSDescription,
            SettingsPath: settingsPath,
            LogsDirectory: logsDirectory,
            Voices: voices,
            SpeechInitializationError: speechInitError);
    }
}
