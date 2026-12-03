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
    string? SpeechInitializationError,
    string? X86BridgeStatus = null)
{
    public string ToFormattedReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Приложение: BookSpeaker {AppVersion}");
        sb.AppendLine($"Разрядность процесса: {(Is64BitProcess ? "x64 (64-разрядный)" : "x86 (32-разрядный)")} [{ProcessArchitecture}]");
        sb.AppendLine($"Среда выполнения: {FrameworkDescription}");
        sb.AppendLine($"Операционная система: {OsDescription}");
        sb.AppendLine($"Файл настроек: {SettingsPath}");
        sb.AppendLine($"Папка логов: {LogsDirectory}");
        if (!string.IsNullOrWhiteSpace(X86BridgeStatus))
        {
            sb.AppendLine($"32-разрядный посредник SAPI5 (x86): {X86BridgeStatus}");
        }
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(SpeechInitializationError))
        {
            sb.AppendLine("Ошибка инициализации SAPI5:");
            sb.AppendLine(SpeechInitializationError);
            sb.AppendLine();
        }

        var x64Count = Voices.Count(v => string.Equals(v.Architecture, "x64", StringComparison.OrdinalIgnoreCase));
        var x86Count = Voices.Count(v => string.Equals(v.Architecture, "x86", StringComparison.OrdinalIgnoreCase));
        var sileroCount = Voices.Count(v =>
            v.Id.Contains(@"TokenEnums\SileroTTS", StringComparison.OrdinalIgnoreCase)
            || v.Description.Contains("Silero", StringComparison.OrdinalIgnoreCase));
        sb.AppendLine($"Движок SAPI5: COM SAPI.SpVoice (совместим с Silero TTS SAPI5, Microsoft, RHVoice)");
        sb.AppendLine($"Доступные голоса SAPI5: всего {Voices.Count} (x64: {x64Count}, x86: {x86Count}, Silero: {sileroCount}):");
        if (Voices.Count == 0)
        {
            sb.AppendLine("  (подходящие SAPI5-голоса не обнаружены)");
            sb.AppendLine();
            sb.AppendLine(SapiDiagnostics.NoVoicesInstruction);
        }
        else
        {
            for (var i = 0; i < Voices.Count; i++)
            {
                var v = Voices[i];
                sb.AppendLine($"  {i + 1}. {v.Name} [{v.Architecture}] | Язык: {v.CultureName} | Пол: {v.Gender} | Возраст: {v.Age}");
                if (!string.IsNullOrWhiteSpace(v.Description))
                {
                    sb.AppendLine($"     Описание: {v.Description}");
                }
            }
        }

        return sb.ToString();
    }
}

/// <summary>
/// Сбор диагностических сведений о среде выполнения и доступных голосах SAPI5.
/// </summary>
public static class SapiDiagnostics
{
    public const string DefaultTestPhrase =
        "Проверка озвучивания BookSpeaker. Приложение работает в шестидесятичетырёхразрядном режиме.";

    public const string NoVoicesInstruction =
        "Подходящие голоса SAPI5 не найдены.\n\n" +
        "BookSpeaker работает как 64-битное приложение (x64) через прямой COM SAPI.SpVoice и поддерживает " +
        "64-разрядные голоса SAPI5 (включая Silero TTS SAPI5: Aidar, Baya, Kseniya, Eugene, Xenia, Microsoft, RHVoice), " +
        "а также 32-разрядные (x86) голоса SAPI5 через встроенный процесс-посредник BookSpeaker.SpeechHost.x86.\n" +
        "Голоса Windows OneCore и Microsoft Speech Platform не являются SAPI5-голосами автоматически.\n\n" +
        "Что сделать:\n" +
        "1. Установите SAPI5-движок синтеза речи, например Silero TTS SAPI5 (Aidar, Baya, Kseniya, Eugene, Xenia) или RHVoice SAPI5.\n" +
        "2. Убедитесь, что рядом с BookSpeaker.exe находится папка x86-host\\BookSpeaker.SpeechHost.x86.exe (для 32-разрядных голосов).\n" +
        "3. Нажмите «Обновить» или перезапустите BookSpeaker.\n" +
        "4. Редактировать системный реестр Windows вручную не требуется.";

    public static DiagnosticsSnapshot Collect(
        Assembly entryAssembly,
        string settingsPath,
        string logsDirectory,
        IReadOnlyList<VoiceDescriptor> voices,
        string? speechInitError,
        string? x86BridgeStatus = null)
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
            SpeechInitializationError: speechInitError,
            X86BridgeStatus: x86BridgeStatus);
    }
}
