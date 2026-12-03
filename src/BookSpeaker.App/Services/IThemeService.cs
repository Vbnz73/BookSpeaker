namespace BookSpeaker.App.Services;

public interface IThemeService
{
    string CurrentTheme { get; }
    void ApplyTheme(string themeName);
}
