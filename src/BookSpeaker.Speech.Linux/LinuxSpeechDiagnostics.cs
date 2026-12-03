using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using BookSpeaker.Core.Models;

namespace BookSpeaker.Speech.Linux;

public static class LinuxSpeechDiagnostics
{
    public const string DefaultTestPhrase =
        "Проверка озвучивания BookSpeaker на Linux. Громкость регулируется в реальном времени.";

    public const string NoVoicesInstruction =
        "Подходящие локальные голоса Linux TTS не найдены.\n\n" +
        "Для Linux Mint 22.1 / Ubuntu 24.04 выполните в терминале:\n" +
        "  sudo apt update && sudo apt install rhvoice rhvoice-russian espeak-ng\n\n" +
        "Также поддерживаются нейросетевые офлайн-голоса Piper TTS:\n" +
        "поместите файлы моделей *.onnx и *.onnx.json в папку ~/.local/share/BookSpeaker/piper-voices/\n" +
        "и нажмите «Обновить» в BookSpeaker.";

    public static string BuildReport(
        Assembly entryAssembly,
        string settingsPath,
        string logsDirectory,
        IReadOnlyList<VoiceDescriptor> voices,
        LinuxAudioPlayerInfo? audioPlayer)
    {
        var version = entryAssembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? entryAssembly.GetName().Version?.ToString()
            ?? "1.0.0";

        var sb = new StringBuilder();
        sb.AppendLine($"Приложение: BookSpeaker {version} (Linux Native)");
        sb.AppendLine($"Архитектура процесса: {RuntimeInformation.ProcessArchitecture}");
        sb.AppendLine($"Среда выполнения: {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"Операционная система: {RuntimeInformation.OSDescription}");
        sb.AppendLine($"Файл настроек: {settingsPath}");
        sb.AppendLine($"Папка логов: {logsDirectory}");
        sb.AppendLine($"Вывод звука: {(audioPlayer is not null ? $"{audioPlayer.Kind} ({audioPlayer.ExecutablePath})" : "не обнаружен (установите pulseaudio-utils или alsa-utils)")}");
        sb.AppendLine();

        var piperCount = voices.Count(v => string.Equals(v.Architecture, "Piper", StringComparison.OrdinalIgnoreCase));
        var rhCount = voices.Count(v => string.Equals(v.Architecture, "RHVoice", StringComparison.OrdinalIgnoreCase));
        var espeakCount = voices.Count(v => string.Equals(v.Architecture, "eSpeak", StringComparison.OrdinalIgnoreCase));

        sb.AppendLine($"Доступные локальные голоса Linux TTS: всего {voices.Count} (Piper: {piperCount}, RHVoice: {rhCount}, eSpeak NG: {espeakCount}):");
        if (voices.Count == 0)
        {
            sb.AppendLine("  (подходящие голоса не обнаружены)");
            sb.AppendLine();
            sb.AppendLine(NoVoicesInstruction);
        }
        else
        {
            for (var i = 0; i < voices.Count; i++)
            {
                var v = voices[i];
                sb.AppendLine($"  {i + 1}. {v.Name} [{v.Architecture}] | Язык: {v.CultureName}");
            }

            if (rhCount == 0 && piperCount == 0)
            {
                sb.AppendLine();
                sb.AppendLine("Совет для лучшего качества русской речи на Linux Mint 22.1:");
                sb.AppendLine("  sudo apt install rhvoice rhvoice-russian");
            }
        }

        return sb.ToString();
    }
}
