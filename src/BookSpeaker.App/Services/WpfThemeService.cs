using System.Windows;

namespace BookSpeaker.App.Services;

/// <summary>
/// Динамическое переключение светлой и тёмной темы WPF через MergedDictionaries.
/// </summary>
public sealed class WpfThemeService : IThemeService
{
    private const string LightThemeUri = "Themes/LightTheme.xaml";
    private const string DarkThemeUri = "Themes/DarkTheme.xaml";

    private ResourceDictionary? _currentThemeDictionary;

    public string CurrentTheme { get; private set; } = "Light";

    public void ApplyTheme(string themeName)
    {
        var normalized = string.Equals(themeName, "Dark", StringComparison.OrdinalIgnoreCase)
            ? "Dark"
            : "Light";

        var app = Application.Current;
        if (app is null)
        {
            CurrentTheme = normalized;
            return;
        }

        var sourceUri = new Uri(
            normalized == "Dark" ? DarkThemeUri : LightThemeUri,
            UriKind.Relative);

        var newDictionary = new ResourceDictionary { Source = sourceUri };
        var merged = app.Resources.MergedDictionaries;

        if (_currentThemeDictionary is not null)
        {
            var existingIndex = merged.IndexOf(_currentThemeDictionary);
            if (existingIndex >= 0)
            {
                merged[existingIndex] = newDictionary;
            }
            else
            {
                merged.Insert(0, newDictionary);
            }
        }
        else
        {
            // Заменяем стартовый словарь темы, подключённый в App.xaml, если он есть.
            var existingTheme = merged.FirstOrDefault(d =>
                d.Source is not null && d.Source.OriginalString.Contains("Themes/", StringComparison.OrdinalIgnoreCase));

            if (existingTheme is not null)
            {
                var idx = merged.IndexOf(existingTheme);
                merged[idx] = newDictionary;
            }
            else
            {
                merged.Insert(0, newDictionary);
            }
        }

        _currentThemeDictionary = newDictionary;
        CurrentTheme = normalized;
    }
}
