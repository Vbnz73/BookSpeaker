namespace BookSpeaker.Speech;

/// <summary>
/// Поиск исполняемого файла 32-разрядного процесса-посредника BookSpeaker.SpeechHost.x86.exe.
/// </summary>
public static class X86SpeechHostLocator
{
    public const string HostFileName = "BookSpeaker.SpeechHost.x86.exe";

    public static string? FindHostExecutable(string? baseDirectory = null)
    {
        var root = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : baseDirectory;

        if (string.IsNullOrWhiteSpace(root))
        {
            return null;
        }

        // 1. Предпочтительное расположение рядом с BookSpeaker.exe (подпапка x86-host или корень).
        var directCandidates = new[]
        {
            Path.Combine(root, "x86-host", HostFileName),
            Path.Combine(root, HostFileName)
        };

        foreach (var candidate in directCandidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        // 2. Поиск в дереве сборки решения при запуске через dotnet run / Visual Studio.
        var preferRelease = root.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);
        var configs = preferRelease ? new[] { "Release", "Debug" } : new[] { "Debug", "Release" };

        var current = new DirectoryInfo(root);
        for (var depth = 0; depth < 6 && current is not null; depth++, current = current.Parent)
        {
            foreach (var cfg in configs)
            {
                var devCandidates = new[]
                {
                    Path.Combine(current.FullName, "src", "BookSpeaker.SpeechHost.x86", "bin", cfg, "net10.0-windows", "win-x86", "publish", HostFileName),
                    Path.Combine(current.FullName, "src", "BookSpeaker.SpeechHost.x86", "bin", cfg, "net10.0-windows", "win-x86", HostFileName),
                    Path.Combine(current.FullName, "BookSpeaker.SpeechHost.x86", "bin", cfg, "net10.0-windows", "win-x86", "publish", HostFileName),
                    Path.Combine(current.FullName, "BookSpeaker.SpeechHost.x86", "bin", cfg, "net10.0-windows", "win-x86", HostFileName)
                };

                foreach (var candidate in devCandidates)
                {
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
        }

        return null;
    }
}
