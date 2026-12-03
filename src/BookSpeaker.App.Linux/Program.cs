using Avalonia;
using BookSpeaker.Formats;

namespace BookSpeaker.App.Linux;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        EncodingRegistration.EnsureRegistered();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
