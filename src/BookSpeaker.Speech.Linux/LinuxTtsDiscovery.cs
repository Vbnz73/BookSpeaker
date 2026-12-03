using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using BookSpeaker.Core.Models;

namespace BookSpeaker.Speech.Linux;

public enum LinuxTtsBackendKind
{
    Piper,
    RhVoice,
    EspeakNg
}

public sealed record LinuxVoiceEntry(
    VoiceDescriptor Descriptor,
    LinuxTtsBackendKind Backend,
    string ExecutablePath,
    string EngineVoiceArgument,
    int DefaultSampleRate = 22050);

public sealed record LinuxAudioPlayerInfo(
    string Kind,
    string ExecutablePath);

public static class LinuxTtsDiscovery
{
    public static LinuxAudioPlayerInfo? FindAudioPlayer()
    {
        var paplay = FindExecutable("paplay");
        if (paplay is not null)
        {
            return new LinuxAudioPlayerInfo("paplay", paplay);
        }

        var pwPlay = FindExecutable("pw-play");
        if (pwPlay is not null)
        {
            return new LinuxAudioPlayerInfo("pw-play", pwPlay);
        }

        var aplay = FindExecutable("aplay");
        if (aplay is not null)
        {
            return new LinuxAudioPlayerInfo("aplay", aplay);
        }

        return null;
    }

    public static IReadOnlyList<LinuxVoiceEntry> DiscoverVoices()
    {
        var voices = new List<LinuxVoiceEntry>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Piper TTS (нейросетевые офлайн-голоса).
        foreach (var entry in DiscoverPiperVoices())
        {
            if (seenNames.Add(entry.Descriptor.Name))
            {
                voices.Add(entry);
            }
        }

        // 2. RHVoice (качественные офлайн-голоса, ставится через apt install rhvoice rhvoice-russian).
        foreach (var entry in DiscoverRhVoiceVoices())
        {
            if (seenNames.Add(entry.Descriptor.Name))
            {
                voices.Add(entry);
            }
        }

        // 3. eSpeak NG (встроенный/базовый офлайн-движок Linux).
        foreach (var entry in DiscoverEspeakVoices())
        {
            if (seenNames.Add(entry.Descriptor.Name))
            {
                voices.Add(entry);
            }
        }

        return voices;
    }

    public static int MapRateToRhVoicePercent(int rate) =>
        Math.Clamp(100 + Math.Clamp(rate, -10, 10) * 8, 50, 200);

    public static string MapRateToPiperLengthScale(int rate)
    {
        // Для Piper меньший length_scale означает более быструю речь.
        var scale = Math.Clamp(1.0 - Math.Clamp(rate, -10, 10) * 0.05, 0.5, 1.6);
        return scale.ToString("0.00", CultureInfo.InvariantCulture);
    }

    public static int MapRateToEspeakWpm(int rate) =>
        Math.Clamp(165 + Math.Clamp(rate, -10, 10) * 12, 80, 320);

    public static Dictionary<string, string> ParseRhVoiceInfo(string content)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(content))
        {
            return map;
        }

        foreach (var rawLine in content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';'))
            {
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            map[key] = value;
        }

        return map;
    }

    public static string MapLanguageNameToCulture(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return string.Empty;
        }

        var normalized = language.Trim().ToLowerInvariant();
        return normalized switch
        {
            "russian" or "ru" or "ru-ru" or "ru_ru" => "ru-RU",
            "english" or "en" or "en-us" or "en_us" => "en-US",
            "en-gb" or "en_gb" => "en-GB",
            "ukrainian" or "uk" or "uk-ua" => "uk-UA",
            "belarusian" or "be" => "be-BY",
            "german" or "de" => "de-DE",
            "french" or "fr" => "fr-FR",
            "spanish" or "es" => "es-ES",
            "polish" or "pl" => "pl-PL",
            "tatar" or "tt" => "tt-RU",
            "kyrgyz" or "ky" => "ky-KG",
            _ => language.Replace('_', '-')
        };
    }

    public static string? FindExecutable(string commandName, params string[] extraCandidatePaths)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Path.Combine(dir, commandName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        foreach (var extra in extraCandidatePaths)
        {
            if (!string.IsNullOrWhiteSpace(extra) && File.Exists(extra))
            {
                return extra;
            }
        }

        return null;
    }

    private static IEnumerable<LinuxVoiceEntry> DiscoverPiperVoices()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var piperExe = FindExecutable(
            "piper",
            Path.Combine(home, ".local", "bin", "piper"),
            "/usr/local/bin/piper",
            "/opt/piper/piper")
            ?? FindExecutable(
                "piper-tts",
                Path.Combine(home, ".local", "bin", "piper-tts"),
                "/usr/local/bin/piper-tts");

        if (piperExe is null)
        {
            yield break;
        }

        var searchDirs = new[]
        {
            Path.Combine(home, ".local", "share", "BookSpeaker", "piper-voices"),
            Path.Combine(home, ".local", "share", "piper-voices"),
            Path.Combine(home, ".local", "share", "piper"),
            "/usr/share/piper-voices",
            "/opt/piper/voices"
        };

        var found = new List<LinuxVoiceEntry>();
        foreach (var dir in searchDirs.Where(Directory.Exists))
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(dir, "*.onnx", SearchOption.AllDirectories);
            }
            catch
            {
                continue;
            }

            foreach (var onnxPath in files)
            {
                var stem = Path.GetFileNameWithoutExtension(onnxPath);
                var culture = InferCultureFromPiperName(stem);
                var sampleRate = ReadPiperSampleRate(onnxPath + ".json");
                var displayName = $"Piper: {stem}";

                found.Add(new LinuxVoiceEntry(
                    Descriptor: new VoiceDescriptor(
                        Id: $"piper:{onnxPath}",
                        Name: displayName,
                        CultureName: culture,
                        Gender: string.Empty,
                        Age: string.Empty,
                        Description: $"Piper TTS ({sampleRate} Гц)",
                        Enabled: true,
                        Architecture: "Piper"),
                    Backend: LinuxTtsBackendKind.Piper,
                    ExecutablePath: piperExe,
                    EngineVoiceArgument: onnxPath,
                    DefaultSampleRate: sampleRate));
            }
        }

        foreach (var voice in found
                     .OrderByDescending(v => v.Descriptor.CultureName.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
                     .ThenBy(v => v.Descriptor.Name, StringComparer.OrdinalIgnoreCase))
        {
            yield return voice;
        }
    }

    private static IEnumerable<LinuxVoiceEntry> DiscoverRhVoiceVoices()
    {
        var rhVoiceExe = FindExecutable("RHVoice-test", "/usr/bin/RHVoice-test", "/usr/local/bin/RHVoice-test");
        if (rhVoiceExe is null)
        {
            yield break;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var voiceRoots = new[]
        {
            Path.Combine(home, ".local", "share", "RHVoice", "voices"),
            "/usr/share/RHVoice/voices",
            "/usr/local/share/RHVoice/voices"
        };

        var discovered = new List<LinuxVoiceEntry>();
        var seenProfiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in voiceRoots.Where(Directory.Exists))
        {
            IEnumerable<string> voiceDirs;
            try
            {
                voiceDirs = Directory.EnumerateDirectories(root);
            }
            catch
            {
                continue;
            }

            foreach (var dir in voiceDirs)
            {
                var infoFile = Path.Combine(dir, "voice.info");
                if (!File.Exists(infoFile))
                {
                    continue;
                }

                Dictionary<string, string> info;
                try
                {
                    info = ParseRhVoiceInfo(File.ReadAllText(infoFile));
                }
                catch
                {
                    continue;
                }

                var profileName = info.TryGetValue("name", out var n) && !string.IsNullOrWhiteSpace(n)
                    ? n
                    : Path.GetFileName(dir);

                if (!seenProfiles.Add(profileName))
                {
                    continue;
                }

                var rawLang = info.TryGetValue("language", out var l) ? l : string.Empty;
                var culture = MapLanguageNameToCulture(rawLang);
                var gender = info.TryGetValue("gender", out var g) ? g : string.Empty;

                discovered.Add(new LinuxVoiceEntry(
                    Descriptor: new VoiceDescriptor(
                        Id: $"rhvoice:{profileName}",
                        Name: $"RHVoice: {profileName}",
                        CultureName: culture,
                        Gender: gender,
                        Age: string.Empty,
                        Description: "RHVoice (локальный синтез речи)",
                        Enabled: true,
                        Architecture: "RHVoice"),
                    Backend: LinuxTtsBackendKind.RhVoice,
                    ExecutablePath: rhVoiceExe,
                    EngineVoiceArgument: profileName,
                    DefaultSampleRate: 24000));
            }
        }

        foreach (var entry in discovered
                     .OrderByDescending(v => v.Descriptor.CultureName.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
                     .ThenBy(v => v.Descriptor.Name, StringComparer.OrdinalIgnoreCase))
        {
            yield return entry;
        }
    }

    private static IEnumerable<LinuxVoiceEntry> DiscoverEspeakVoices()
    {
        var espeakExe = FindExecutable("espeak-ng", "/usr/bin/espeak-ng")
            ?? FindExecutable("espeak", "/usr/bin/espeak");

        if (espeakExe is null)
        {
            yield break;
        }

        var presets = new (string Arg, string DisplayName, string Culture, string Gender)[]
        {
            ("ru", "eSpeak NG: Русский (стандартный)", "ru-RU", "Male"),
            ("ru+f3", "eSpeak NG: Русский (женский)", "ru-RU", "Female"),
            ("ru+m3", "eSpeak NG: Русский (мужской)", "ru-RU", "Male"),
            ("en-us", "eSpeak NG: English (US)", "en-US", "Male"),
            ("en-gb", "eSpeak NG: English (UK)", "en-GB", "Male")
        };

        foreach (var preset in presets)
        {
            yield return new LinuxVoiceEntry(
                Descriptor: new VoiceDescriptor(
                    Id: $"espeak:{preset.Arg}",
                    Name: preset.DisplayName,
                    CultureName: preset.Culture,
                    Gender: preset.Gender,
                    Age: string.Empty,
                    Description: "eSpeak NG (встроенный системный синтезатор)",
                    Enabled: true,
                    Architecture: "eSpeak"),
                Backend: LinuxTtsBackendKind.EspeakNg,
                ExecutablePath: espeakExe,
                EngineVoiceArgument: preset.Arg,
                DefaultSampleRate: 22050);
        }
    }

    private static string InferCultureFromPiperName(string stem)
    {
        // Имена моделей Piper обычно имеют вид ru_RU-irina-medium или en_US-amy-medium.
        var dash = stem.IndexOf('-');
        var prefix = dash > 0 ? stem[..dash] : stem;
        if (prefix.Length >= 2)
        {
            return MapLanguageNameToCulture(prefix);
        }

        return string.Empty;
    }

    private static int ReadPiperSampleRate(string jsonPath)
    {
        try
        {
            if (!File.Exists(jsonPath))
            {
                return 22050;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            if (doc.RootElement.TryGetProperty("audio", out var audio)
                && audio.TryGetProperty("sample_rate", out var sr)
                && sr.TryGetInt32(out var value)
                && value >= 8000
                && value <= 96000)
            {
                return value;
            }
        }
        catch
        {
            // Используем стандартную частоту дискретизации Piper.
        }

        return 22050;
    }
}
